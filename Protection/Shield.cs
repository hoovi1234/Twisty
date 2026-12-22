using System;
using Twisty.Config;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Protection;

/// <summary>
/// Twisty's protection against mod-menu crash, lag and kick attacks. Everything here changes only how this game
/// treats what it receives (ignoring an event, a grab or a room trigger, or putting the player back after an
/// impossible jump); nothing is sent. The parts:
/// <list type="bullet">
/// <item><see cref="EventFirewall"/>: event floods, broken lag/crash events, rig-deleting events.</item>
/// <item><see cref="VoiceGuard"/>: voice streams with a format that crashes Unity's audio.</item>
/// <item><see cref="ArcadeGuard"/>: arcade game state from the master that would make the game simulate billions of frames.</item>
/// <item><see cref="ZoneDataGuard"/>: fake zone and Monke Blocks data (crash on join).</item>
/// <item>Remote-grab block and anti-kick (<c>Patches/ShieldPatches.cs</c>).</item>
/// <item><see cref="CrashGuard"/>: the local player's position and speed watchdog.</item>
/// </list>
/// Attackers get the ATTACKING YOU flag; what was blocked is listed on the desktop window's Shield tab.
/// </summary>
internal static class Shield
{
    /// <summary>After another player pushes you, room triggers are held off this long.</summary>
    private const float PushHoldSeconds = 4f;

    private static float s_lastPush = -999f;

    internal static bool On => Settings.ShieldEnabled == null || Settings.ShieldEnabled.Value;
    internal static bool BadEvents => On && (Settings.ShieldBadEvents == null || Settings.ShieldBadEvents.Value);
    internal static bool RemoteGrabs => On && (Settings.ShieldRemoteGrabs == null || Settings.ShieldRemoteGrabs.Value);
    internal static bool AntiKick => On && (Settings.ShieldAntiKick == null || Settings.ShieldAntiKick.Value);
    internal static bool CrashGuardOn => On && (Settings.ShieldCrashGuard == null || Settings.ShieldCrashGuard.Value);
    internal static int FloodLimit => Settings.ShieldFloodLimit != null ? Mathf.Clamp(Settings.ShieldFloodLimit.Value, 60, 1000) : 150;

    // ---- log of what was blocked (desktop window) ------------------------------------------------------------

    internal struct Entry
    {
        public string Text;
        public string Who;
        public DateTime At;
        public int Repeats;
    }

    private static readonly Entry[] s_log = new Entry[8];
    private static int s_logCount;

    /// <summary>Raised for every block with its text and who did it ("" when unknown). Handlers must be cheap.</summary>
    internal static event Action<string, string>? Blocked;

    /// <summary>Total things blocked this session.</summary>
    internal static int BlockedCount { get; private set; }

    /// <summary>The latest blocks, newest first.</summary>
    internal static int LogCount => s_logCount;

    internal static Entry LogAt(int i) => s_log[i];

    /// <summary>
    /// Counts a block and logs it. Repeats of the newest entry (same text and player) only bump its counter, so a
    /// flood is one line. <paramref name="text"/> should be a constant or cached string: this runs per blocked event.
    /// </summary>
    internal static void Note(string text, int actor)
    {
        BlockedCount++;
        string who = WhoIs(actor);
        Blocked?.Invoke(text, who);
        if (s_logCount > 0 && ReferenceEquals(s_log[0].Text, text) && s_log[0].Who == who)
        {
            s_log[0].Repeats++;
            s_log[0].At = DateTime.Now;
            return;
        }
        for (int i = Math.Min(s_logCount, s_log.Length - 1); i > 0; i--)
            s_log[i] = s_log[i - 1];
        s_log[0] = new Entry { Text = text, Who = who, At = DateTime.Now, Repeats = 1 };
        if (s_logCount < s_log.Length)
            s_logCount++;
        Log.Info("[Shield] " + text + (who.Length > 0 ? " (" + who + ")" : ""));
    }

    private static string WhoIs(int actor)
    {
        if (actor <= 0)
            return "";
        PlayerInfo? info = PlayerTracker.Instance?.GetByActor(actor);
        return info != null && info.DisplayName.Length > 0 ? info.DisplayName : "player #" + actor;
    }

    // ---- pushes and anti-kick ----------------------------------------------------------------------------------

    /// <summary>The actor who last grabbed or threw you, or 0 when unknown (knockback doesn't say who).</summary>
    internal static int LastPusher { get; private set; }

    /// <summary>Something outside your own movement pushed, threw, launched or grabbed you.</summary>
    internal static void MarkPushed(int actor = 0)
    {
        s_lastPush = Time.time;
        if (actor > 0)
            LastPusher = actor;
    }

    /// <summary>True while room triggers should not move you: anti-kick is on and you were pushed a moment ago.</summary>
    internal static bool HoldTriggers => AntiKick && Time.time - s_lastPush < PushHoldSeconds;
}
