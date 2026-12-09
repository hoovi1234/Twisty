using System;
using System.Collections.Generic;
using GorillaNetworking;
using PlayFab;
using PlayFab.ClientModels;
using UnityEngine;

namespace Twisty.Players;

/// <summary>Report categories, matching the game's own scoreboard report buttons.</summary>
public enum ReportReason
{
    HateSpeech = 0,
    Cheating = 1,
    Toxicity = 2,
}

/// <summary>
/// Report and mute from the tablet, through the game's own code paths so the result is exactly what pressing
/// the buttons on a stump scoreboard does.
/// <para>
/// <b>Report</b>: finds the player's line on any loaded scoreboard and calls its <c>SetReportState(false, type)</c>
/// (the game's handler for a report category press). That sends the game's report event once per category and
/// marks the line as reported, so the scoreboard cannot send a duplicate. When no scoreboard line exists
/// (map without a scoreboard), the game's static <c>ReportPlayer</c> is called instead and the category is
/// remembered here for the rest of the room.
/// </para>
/// <para>
/// <b>Mute</b>: the line's <c>PressButton(on, Mute)</c> when a line exists; otherwise the same steps it performs
/// (PlayerPrefs entry keyed by user ID, manual mute on the rig's voice, the game's mute report timer).
/// The mute is remembered by the game across sessions, exactly like a scoreboard mute.
/// </para>
/// Main thread only.
/// </summary>
internal static class Moderation
{
    // Reports sent through the fallback path (no scoreboard line), per user ID: bit per ReportReason.
    private static readonly Dictionary<string, int> s_fallbackReports = new(StringComparer.Ordinal);
    private static string? s_fallbackRoom;

    /// <summary>Bumped whenever a report or mute changes, so UI can refresh cheaply.</summary>
    internal static int Stamp { get; private set; }

    internal static bool CanModerate(PlayerInfo? info) =>
        info != null && info.Player != null && !string.IsNullOrEmpty(info.UserId) && !info.Player.IsLocal;

    // ------------------------------------------------------------------ mute

    internal static bool IsMuted(PlayerInfo? info)
    {
        if (!CanModerate(info))
            return false;

        GorillaPlayerScoreboardLine? line = FindLine(info!.Player!);
        if (line != null)
            return line.mute != 0;

        RigContainer? rc = FindRig(info.Player!);
        if (rc != null)
            return rc.IsMutedFor(RigContainer.MuteReason.Manual);
        return PlayerPrefs.GetInt(info.UserId, 0) != 0;
    }

    /// <summary>Mutes or unmutes the player's voice for you. Returns false when the player cannot be moderated.</summary>
    internal static bool SetMuted(PlayerInfo? info, bool muted)
    {
        if (!CanModerate(info))
            return false;
        NetPlayer player = info!.Player!;

        GorillaPlayerScoreboardLine? line = FindLine(player);
        if (line != null && line.playerVRRig != null && line.muteButton != null)
        {
            // A physical press flips the button's own isOn before calling PressButton; mirror that so the
            // scoreboard button shows the right state and its next press toggles from it.
            line.muteButton.isOn = muted;
            line.PressButton(muted, GorillaPlayerLineButton.ButtonType.Mute);
            SyncOtherLines(player, line);
        }
        else
        {
            int value = muted ? 1 : 0;
            PlayerPrefs.SetInt(player.UserId, value);
            RigContainer? rc = FindRig(player);
            if (rc != null)
            {
                rc.hasManualMute = true;
                rc.SetMuted(RigContainer.MuteReason.Manual, muted);
            }
            PlayerPrefs.Save();
            GorillaScoreboardTotalUpdater.ReportMute(player, value);
        }

        Stamp++;
        return true;
    }

    // ------------------------------------------------------------------ report

    internal static bool IsReported(PlayerInfo? info, ReportReason reason)
    {
        if (!CanModerate(info))
            return false;
        ResetFallbackIfRoomChanged();

        GorillaPlayerScoreboardLine? line = FindLine(info!.Player!);
        if (line != null && LineReported(line, reason))
            return true;
        return s_fallbackReports.TryGetValue(info.UserId, out int mask) && (mask & (1 << (int)reason)) != 0;
    }

    /// <summary>
    /// Sends one report for <paramref name="reason"/>, unless this player was already reported for it in this
    /// room. Returns true when a report was sent.
    /// </summary>
    internal static bool Report(PlayerInfo? info, ReportReason reason)
    {
        if (!CanModerate(info) || IsReported(info, reason))
            return false;
        NetPlayer player = info!.Player!;
        var type = (GorillaPlayerLineButton.ButtonType)(int)reason;

        GorillaPlayerScoreboardLine? line = FindLine(player);
        bool sent = false;
        if (line != null)
        {
            try
            {
                line.SetReportState(false, type);
                sent = LineReported(line, reason);
            }
            catch (Exception ex)
            {
                // SetReportState sends first and redraws the scoreboard after; only fall back if it did not send.
                Twisty.Log.Once("Moderation.Report.line", ex);
                sent = LineReported(line, reason);
            }
        }

        if (!sent)
        {
            string name = info.DisplayName.Length > 0 ? info.DisplayName : player.NickName ?? string.Empty;
            GorillaPlayerScoreboardLine.ReportPlayer(player.UserId, type, name);
            sent = true;
        }

        s_fallbackReports.TryGetValue(info.UserId, out int mask);
        s_fallbackReports[info.UserId] = mask | (1 << (int)reason);
        Stamp++;
        Twisty.Log.Info($"Reported {info.DisplayName} for {reason}.");
        return sent;
    }

    // ------------------------------------------------------------------ helpers

    private static bool LineReported(GorillaPlayerScoreboardLine line, ReportReason reason) => reason switch
    {
        ReportReason.HateSpeech => line.reportedHateSpeech,
        ReportReason.Cheating => line.reportedCheating,
        ReportReason.Toxicity => line.reportedToxicity,
        _ => false,
    };

    /// <summary>The first live scoreboard line showing <paramref name="player"/>, or null.</summary>
    private static GorillaPlayerScoreboardLine? FindLine(NetPlayer player)
    {
        List<GorillaPlayerScoreboardLine>? lines = GorillaScoreboardTotalUpdater.allScoreboardLines;
        if (lines == null)
            return null;
        int actor = player.ActorNumber;
        for (int i = 0; i < lines.Count; i++)
        {
            GorillaPlayerScoreboardLine line = lines[i];
            if (line != null && line.linePlayer != null && line.linePlayer.ActorNumber == actor)
                return line;
        }
        return null;
    }

    /// <summary>Other scoreboards showing the same player pick up the new mute state from the one we pressed.</summary>
    private static void SyncOtherLines(NetPlayer player, GorillaPlayerScoreboardLine pressed)
    {
        List<GorillaPlayerScoreboardLine>? lines = GorillaScoreboardTotalUpdater.allScoreboardLines;
        if (lines == null)
            return;
        int actor = player.ActorNumber;
        for (int i = 0; i < lines.Count; i++)
        {
            GorillaPlayerScoreboardLine line = lines[i];
            if (line == null || line == pressed || line.linePlayer == null || line.linePlayer.ActorNumber != actor)
                continue;
            line.mute = pressed.mute;
            line.isMuteManual = pressed.isMuteManual;
            if (line.muteButton != null)
            {
                line.muteButton.isOn = pressed.mute != 0;
                line.muteButton.isAutoOn = false;
                line.muteButton.UpdateColor();
            }
        }
    }

    private static RigContainer? FindRig(NetPlayer player)
    {
        VRRigCache? cache = VRRigCache.Instance;
        if (cache == null)
            return null;
        RigContainer rc = null!;
        return cache.TryGetVrrig(player, out rc) ? rc : null;
    }

    private static void ResetFallbackIfRoomChanged()
    {
        string room = PlayerTracker.Instance != null ? PlayerTracker.Instance.RoomCode : string.Empty;
        if (string.Equals(room, s_fallbackRoom, StringComparison.Ordinal))
            return;
        s_fallbackRoom = room;
        s_fallbackReports.Clear();
    }
}

/// <summary>
/// Account creation date ("joined") per player, looked up once per user ID through PlayFab's GetAccountInfo
/// (the Photon user ID in Gorilla Tag is the PlayFab ID). One request at a time; results are cached for the
/// session, failures are cached too so a bad ID is never retried in a loop.
/// </summary>
internal static class AccountAge
{
    internal enum State { Unknown, Pending, Ready, Failed }

    private struct Entry
    {
        public State State;
        public DateTime Created;
    }

    private static readonly Dictionary<string, Entry> s_cache = new(StringComparer.Ordinal);
    private static string? s_inFlight;
    private static float s_inFlightSince;

    /// <summary>Bumped whenever a lookup finishes, so UI can refresh cheaply.</summary>
    internal static int Stamp { get; private set; }

    /// <summary>Current state for <paramref name="userId"/>; starts a lookup when none was made yet.</summary>
    internal static State Get(string? userId, out DateTime created)
    {
        created = default;
        if (string.IsNullOrEmpty(userId))
            return State.Failed;

        if (s_cache.TryGetValue(userId!, out Entry e))
        {
            created = e.Created;
            if (e.State != State.Pending || !string.Equals(s_inFlight, userId, StringComparison.Ordinal))
                return e.State;
        }

        // A request that never called back (network loss) frees the slot after 15 s.
        if (s_inFlight != null && Time.realtimeSinceStartup - s_inFlightSince > 15f)
        {
            Finish(s_inFlight, State.Failed, default);
            s_inFlight = null;
        }

        if (s_inFlight != null)
            return string.Equals(s_inFlight, userId, StringComparison.Ordinal) ? State.Pending : State.Unknown;

        if (!PlayFabClientAPI.IsClientLoggedIn())
            return State.Unknown;

        Start(userId!);
        return State.Pending;
    }

    private static void Start(string userId)
    {
        s_inFlight = userId;
        s_inFlightSince = Time.realtimeSinceStartup;
        s_cache[userId] = new Entry { State = State.Pending };
        try
        {
            PlayFabClientAPI.GetAccountInfo(new GetAccountInfoRequest { PlayFabId = userId },
                result =>
                {
                    DateTime created = result?.AccountInfo != null ? result.AccountInfo.Created : default;
                    Finish(userId, created != default ? State.Ready : State.Failed, created);
                },
                error =>
                {
                    Finish(userId, State.Failed, default);
                },
                null, null);
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("AccountAge.Start", ex);
            Finish(userId, State.Failed, default);
        }
    }

    private static void Finish(string userId, State state, DateTime created)
    {
        s_cache[userId] = new Entry { State = state, Created = created };
        if (string.Equals(s_inFlight, userId, StringComparison.Ordinal))
            s_inFlight = null;
        Stamp++;
    }
}
