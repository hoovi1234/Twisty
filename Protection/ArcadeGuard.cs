using System;
using Photon.Pun;
using Photon.Realtime;
using Twisty.Players;
using UnityEngine;

namespace Twisty.Protection;

/// <summary>
/// Arcade crash guard. When you join, and every so often after, the master sends each player the arcade machine's
/// game state with the server time it was taken at (<c>ArcadeGame_JoinGameData_RPC</c>), and the game simulates
/// every 30 fps frame between then and now in one loop on the main thread (<c>RollbackGameEngine.JoinGameInProgress</c>).
/// It only checks that the sender is the master and the time is a number. The master crash guns send a time years
/// in the past, so your game runs about two billion frames and freezes; a time far in the future overflows the
/// frame count into the same loop.
/// <para>
/// A real anchor is about two seconds old (the engine keeps 6 s of history and sends one 1.5 s old), so an anchor
/// more than <see cref="MaxCatchUpSeconds"/> from the server time either way is dropped. In-range ones are also
/// capped at <see cref="CatchUpBudgetPerSecond"/> of simulation a second in total, so a flood can't lag you either.
/// </para>
/// </summary>
internal static class ArcadeGuard
{
    internal const string Why = "Arcade crash: fake arcade game catch-up";
    private const string FlagReason = "Sent an arcade crash (freezes your game)";

    /// <summary>Not a Photon code: tells the flag's repeat check this was the arcade.</summary>
    private const byte ArcadeCode = 0xF5;

    private const double MaxCatchUpSeconds = 30.0;
    private const double CatchUpBudgetPerSecond = 60.0;

    private static int s_second = -1;
    private static double s_used;

    /// <summary>False to drop the arcade join data. The game ignores it unless the master sent it, and so does this.</summary>
    internal static bool Allow(double anchorFrameTimestamp, Player? sender)
    {
        if (!Shield.BadEvents || sender == null || sender.IsLocal || !sender.IsMasterClient
            || double.IsNaN(anchorFrameTimestamp) || double.IsInfinity(anchorFrameTimestamp))
            return true;

        double behind = Math.Abs(PhotonNetwork.Time - anchorFrameTimestamp);
        int second = (int)Time.realtimeSinceStartup;
        if (second != s_second)
        {
            s_second = second;
            s_used = 0;
        }
        if (behind <= MaxCatchUpSeconds && s_used + behind <= CatchUpBudgetPerSecond)
        {
            s_used += behind;
            return true;
        }

        Shield.Note(Why, sender.ActorNumber);
        MenuEventWatch.Flag(sender.ActorNumber, Suspicion.Attack, ArcadeCode, FlagReason);
        return false;
    }
}
