using System;
using GorillaGameModes;
using GorillaLocomotion;
using GorillaLocomotion.Climbing;
using GorillaLocomotion.Swimming;
using GorillaTag.Gravity;
using GorillaTagScripts;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Players;

/// <summary>
/// Compares how a player moves with the game's own movement rules.
/// <para>Whether they can touch anything is worked out here, from this client's copy of the map: the game only syncs it
/// while two players hold hands. So a player is only judged in the same zone as the local player, where the map is loaded,
/// in zones with plain gravity (<see cref="PlainZone"/>), at normal size, and not on a rope, board, moving surface or
/// another player's hand. Wind, water, gravity zones and climbables near the path veto a hover.</para>
/// <list type="bullet">
/// <item>FLYING: gravity didn't pull them down (<see cref="FlightTracker"/>), twice within 30 s.</item>
/// <item>SPEED: most jumps leave faster than the game mode allows them (<see cref="JumpLimit"/>).</item>
/// </list>
/// Read-only and allocation-free, except the reason text when a flag is raised.
/// </summary>
internal static class MovementCheck
{
    // The game keeps hands within GTPlayer.maxArmLength (1 m) of the head; the rest is hand size, lag and a margin.
    private const float ClearRadius = 1.8f;
    private const float VetoRadius = 2.5f;
    private const float ExemptSeconds = 3f;         // after a rope, board, teleport...: the throw that follows is legitimate
    private const float ScaleTolerance = 0.05f;

    private const int HoversToFlag = 2;
    private const float HoverWindow = 30f;
    private const float FlyingLatchSeconds = 60f;

    // Head movement adds up to about 1 m/s to a single jump, and knockback, slopes and launchers beat the limit now and
    // then, so one jump proves nothing: most of the last eight have to be too fast.
    private const float JumpLimitFactor = 1.05f;
    private const float JumpLimitSlack = 0.4f;
    private const int FastJumpsToFlag = 5;
    private const float FastJumpWindow = 60f;
    private const float FastFallSeconds = 2f;       // a hard landing on a slope can turn a fall into speed
    private const float LimitHoldSeconds = 3f;      // the limit changes with tags; both sides learn that at different times
    private const float SpeedLatchSeconds = 60f;
    private const float DefaultJumpLimit = 6.5f;    // what the game uses with no game mode running

    private static readonly Collider[] s_near = new Collider[128];

    internal static void OnPacket(PlayerInfo info, in InputStruct data, Vector3 position, bool exempt, float now)
    {
        VRRig? rig = info.Rig;
        FlightTracker flight = info.Flight;
        if (exempt)
            info.MoveExemptUntil = now + ExemptSeconds;
        if (rig == null || now < info.MoveExemptUntil || !CanJudge(rig))
        {
            flight.Reset();
            info.NearSurface = false;
            return;
        }

        float limit = JumpLimit(info, now);
        if (rig.LatestVelocity().y < -limit)
            info.FastFallUntil = now + FastFallSeconds;

        if (Physics.CheckSphere(position, ClearRadius, LaserPointer.LocomotionMask(), QueryTriggerInteraction.Ignore))
        {
            flight.Reset();
            info.NearSurface = true;
            info.LastSurface = position;
            return;
        }

        FlightTracker.Result result = flight.Add(data.serverTimeStamp, position, Physics.gravity.magnitude, info.NearSurface);
        info.NearSurface = false;
        if (result == FlightTracker.Result.Launch)
        {
            if (now >= info.FastFallUntil)
                OnLaunch(info, flight.LaunchSpeed, limit, now);
        }
        else if (result == FlightTracker.Result.Fall)
        {
            if (flight.Missing >= FlightTracker.HoverMissing && !Vetoed(flight.Start, position))
                OnHover(info, flight.Missing, now);
            flight.Continue(data.serverTimeStamp, position);
        }
    }

    private static void OnLaunch(PlayerInfo info, float speed, float limit, float now)
    {
        info.JumpCount++;
        if (speed > info.JumpFastest)
        {
            info.JumpFastest = speed;
            info.JumpFastestLimit = limit;
        }

        bool fast = speed > limit * JumpLimitFactor + JumpLimitSlack && !OnFastSurface(info.LastSurface);
        info.JumpHistory = (byte)((info.JumpHistory << 1) | (fast ? 1 : 0));   // the last eight jumps
        if (!fast)
            return;

        float[] times = info.FastJumpTimes;
        times[info.FastJumpHead] = now;
        info.FastJumpHead = (info.FastJumpHead + 1) % times.Length;
        int recent = 0;
        for (int i = 0; i < times.Length; i++)
        {
            if (now - times[i] <= FastJumpWindow)
                recent++;
        }
        if (recent < FastJumpsToFlag || Bits(info.JumpHistory) < FastJumpsToFlag)
            return;

        info.SpeedUntil = Mathf.Max(info.SpeedUntil, now + SpeedLatchSeconds);
        if (!info.HasFlag(Suspicion.Speed))
            info.SetFlag(Suspicion.Speed, $"Jumps at {speed:0.0} m/s, game max {limit:0.0}");
    }

    private static void OnHover(PlayerInfo info, float missing, float now)
    {
        info.HoverCount++;
        bool second = now - info.LastHover <= HoverWindow;
        info.LastHover = now;
        if (!second && !info.HasFlag(Suspicion.Flying))
            return;

        info.FlyingUntil = now + FlyingLatchSeconds;
        if (!info.HasFlag(Suspicion.Flying))
            info.SetFlag(Suspicion.Flying, missing >= 0.85f ? "Not falling with nothing in reach" : "Falling far too slowly");
    }

    private static int Bits(int value)
    {
        int n = 0;
        for (; value != 0; value &= value - 1)
            n++;
        return n;
    }

    // ------------------------------------------------------------------ who can be judged

    private static bool CanJudge(VRRig rig)
    {
        if (Mathf.Abs(rig.scaleFactor - 1f) > ScaleTolerance)
            return false;   // jump speed and gravity change with size
        ZoneEntityBSP? theirs = rig.zoneEntity;
        VRRig? local = VRRig.LocalRig;
        ZoneEntityBSP? mine = local != null ? local.zoneEntity : null;
        if (theirs == null || mine == null)
            return false;
        GTZone zone = theirs.currentZone;
        if (zone != mine.currentZone || !PlainZone(zone))
            return false;
        GreyZoneManager grey = GreyZoneManager.Instance;
        if (grey != null && grey.GreyZoneActive)
            return false;   // low gravity for everyone
        return PlainMode(GorillaGameManager.instance);
    }

    /// <summary>Maps with normal gravity and no gliders, swimming, boards, building or gadgets.</summary>
    private static bool PlainZone(GTZone zone) => zone is GTZone.forest or GTZone.city or GTZone.cityNoBuildings
        or GTZone.forestWithCity or GTZone.basement or GTZone.canyon or GTZone.mountain or GTZone.cave or GTZone.mines
        or GTZone.attic or GTZone.mall or GTZone.ranked;

    /// <summary>Modes that leave movement alone. Super modes have gadgets, guardians throw people, custom maps set their own rules.</summary>
    private static bool PlainMode(GorillaGameManager? mode)
    {
        if (mode == null)
            return true;
        return mode.GameType() is GameModeType.Casual or GameModeType.Infection or GameModeType.HuntDown
            or GameModeType.Paintbrawl or GameModeType.Ambush or GameModeType.FreezeTag or GameModeType.Ghost
            or GameModeType.InfectionCompetitive;
    }

    /// <summary>
    /// The fastest jump the game allows this player now, as their own game works it out
    /// (<c>GorillaTagManager.LocalPlayerSpeed</c>): taggers are faster, less so the more there are.
    /// </summary>
    private static float JumpLimit(PlayerInfo info, float now)
    {
        float limit = ModeLimit(GorillaGameManager.instance, info.Player);
        if (limit >= info.JumpLimitHeld || now >= info.JumpLimitHeldUntil)
        {
            info.JumpLimitHeld = limit;
            info.JumpLimitHeldUntil = now + LimitHoldSeconds;
        }
        return info.JumpLimitHeld;
    }

    private static float ModeLimit(GorillaGameManager? mode, NetPlayer? player)
    {
        if (mode == null)
            return DefaultJumpLimit;
        float slow = Mathf.Max(mode.slowJumpLimit, DefaultJumpLimit), fast = Mathf.Max(mode.fastJumpLimit, slow);
        GameModeType type = mode.GameType();
        if (type == GameModeType.Casual)
            return slow;
        if (type != GameModeType.Infection || mode is not GorillaTagManager tag || player == null)
            return fast;
        if (tag.isCurrentlyTag)
            return player.Equals(tag.currentIt) ? fast : slow;
        if (tag.currentInfected == null || !tag.currentInfected.Contains(player))
            return slow;
        int count = GameMode.ParticipatingPlayers.Count;
        return count < 2 ? fast : slow + (fast - slow) / (count - 1) * (count - tag.currentInfected.Count);
    }

    /// <summary>Something along the path can legitimately hold a player up.</summary>
    private static bool Vetoed(Vector3 from, Vector3 to)
    {
        int count = Physics.OverlapCapsuleNonAlloc(from, to, VetoRadius, s_near, ~0, QueryTriggerInteraction.Collide);
        bool veto = count >= s_near.Length;     // too crowded to be sure
        for (int i = 0; i < count; i++)
        {
            Collider c = s_near[i];
            s_near[i] = null!;
            if (veto || c == null)
                continue;
            veto = c.GetComponentInParent<ForceVolume>() != null || c.GetComponentInParent<WaterVolume>() != null
                || c.GetComponentInParent<BasicGravityZone>() != null || c.GetComponentInParent<GravityOverrideVolume>() != null
                || c.GetComponentInParent<GorillaClimbable>() != null || c.GetComponentInParent<GliderHoldable>() != null;
        }
        return veto;
    }

    /// <summary>Some surfaces raise the jump limit themselves.</summary>
    private static bool OnFastSurface(Vector3 at)
    {
        int count = Physics.OverlapSphereNonAlloc(at, ClearRadius, s_near, LaserPointer.LocomotionMask(), QueryTriggerInteraction.Ignore);
        bool fast = count >= s_near.Length;
        for (int i = 0; i < count; i++)
        {
            Collider c = s_near[i];
            s_near[i] = null!;
            if (!fast && c != null && c.TryGetComponent(out GorillaSurfaceOverride surface))
                fast = surface.extraVelMaxMultiplier > 1f;
        }
        return fast;
    }

    // ------------------------------------------------------------------ log

    /// <summary>One line per player who leaves, so the limits can be checked against how people really move.</summary>
    internal static void LogSummary(PlayerInfo info)
    {
        if (info.JumpCount < 5 && info.HoverCount == 0)
            return;
        Log.Info($"[Movement] {info.DisplayName}: {info.JumpCount} jumps measured, fastest {info.JumpFastest:0.0} m/s (game max {info.JumpFastestLimit:0.0}), "
            + $"{info.HoverCount} hovers, longest reach {info.ReachMax:0.00} m.");
    }
}
