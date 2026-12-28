using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using GorillaNetworking;
using Twisty.Config;
using Twisty.Utilities;
using UnityEngine;

namespace Twisty.Players;

/// <summary>
/// Heuristic cheat signals for remote players. Everything a remote client sends is under its control,
/// so these are hints, not proof.
/// <para><see cref="OnPacket"/> runs for every received rig serialize (sample collection, latching events);
/// <see cref="Evaluate"/> runs a few times per second per player (sustained-duration decisions, expiry, polling checks).</para>
/// Reasons are built only when a flag is raised or its displayed numbers change, never per frame.
/// </summary>
public static class CheatDetector
{
    // General
    private const float WarmupSeconds = 5f;          // ignore fps samples right after the first packet
    private const float MovementWarmupSeconds = 3f;  // ignore movement checks right after the first packet
    private const float StalePacketSeconds = 1.5f;   // no new sustained flags when packets stopped

    // FPS
    private const float LowFpsGapTolerance = 1f;     // brief good samples do not break a low streak
    private const float LowFpsRecoverSeconds = 3f;
    private const float ZeroFpsSeconds = 2f;
    private const float ZeroFpsRecoverSeconds = 5f;
    private const float MismatchDelta = 60f;
    private const float MismatchSeconds = 5f;
    private const float MismatchRecoverSeconds = 3f;
    private const float FpsEmaTimeConstant = 1.5f;
    private const int MaxPacketFps = 255;

    // Packet bits
    private const float NonVanillaLatchSeconds = 30f;
    private const int TeleportBit = 0x100;
    private const int PortalBit = 0x800000;
    // Rope, rope-photon-view, hand link (carried/thrown), hoverboard, moving surface: legitimately fast.
    private const int SpeedExemptMask = TeleportBit | PortalBit | 0x400 | 0x800 | 0x1000 | 0x2000 | 0x8000;

    // Movement
    private const float TeleportDistance = 6f;
    private const float TeleportPlausibleSpeed = 30f; // allowance for gaps between packets (packet loss)
    private const double TeleportMaxPacketGap = 2.0;
    private const float TeleportWindowSeconds = 30f;
    private const float TeleportLatchSeconds = 30f;
    private const int TeleportsToFlag = 2;

    // ii Reborn's invisibility (Invisible, Stalker Rig, Invis on Touch) parks the rig exactly 64 m under the player. That
    // is one jump, so it is flagged on its own: straight down, by that distance.
    private const float VanishDrop = 64f;
    private const float VanishDropSlack = 3f;
    private const float VanishSideways = 3f;
    private const float VanishLatchSeconds = 120f;

    // Other menus (ii's Quest port among them) park it 99999 m down. Synced positions stop at -1024 m, so it shows up at
    // exactly that depth, where no map reaches.
    private const float HiddenDepth = -1023.5f;
    private const float SpeedLimit = 25f;
    private const int SpeedPackets = 3;
    private const float SpeedLatchSeconds = 10f;
    // The game keeps hands within GTPlayer.maxArmLength of the head (LongArmsLimit).
    private const float LongArmsRatio = 1.45f;
    private const float LongArmsFloor = 1.2f;
    private const float LongArmsSlack = 0.2f;
    private const float LongArmsSeconds = 1.5f;
    private const float LongArmsRecoverSeconds = 3f;

    // Tags
    private const float TagRange = 6f;
    private const float TagSlack = 1.5f;
    private const float TagRollbackSeconds = 0.5f;
    private const float FarTagLatchSeconds = 60f;

    // Rate detections: N events (the ring size) within the window.
    private const float TagSpamWindow = 1.5f;      // 4 tags
    private const float TagSpamLatchSeconds = 30f;
    private const float NameSpamWindow = 60f;      // 3 name changes
    private const float NameSpamLatchSeconds = 60f;
    private const float ColorSpamWindow = 3f;      // 10 colour changes
    private const float ColorSpamLatchSeconds = 30f;

    // Polling checks
    private const float PropScanInterval = 2f;
    private const float NoUserIdGraceSeconds = 3f;
    private const int MaxNameLength = 12;
    private const int MaxReasonLength = 40;
    /// <summary>Longest key shown in full in DETAILS (a guard against junk keys, not a display limit).</summary>
    private const int MaxKeyLength = 64;

    private const string ReasonHidden = "Invisible: hidden far below the map";
    private const string ReasonVanished = "Went invisible: dropped 64 m straight down";
    private const string ReasonPacketFlags = "Unused packet flag bits set";
    private const string ReasonCompetitiveBits = "Unused fps/turn bits set";
    private const string ReasonTurnValue = "Impossible turn setting sent";
    private const string ReasonStatsBits = "Unused player-stats bits set";
    private const string ReasonNoUserId = "No user ID in room";
    private const string ReasonNameChars = "Name has non-alphanumeric chars";

    private static readonly HashSet<string> s_knownPlayerProperties = new(StringComparer.Ordinal)
    {
        "didTutorial", "mothershipId", "platform", "gtfcExpirationTime", "isRedTeam",
        Network.Share.Key,   // Twisty's own
    };

    private static readonly List<string> s_unknownKeys = new(8);
    private const int TweakPackets = 5;
    private const float TweakLatchSeconds = 30f;

    private static readonly StringBuilder s_reason = new(64);
    private static readonly List<PropMod> s_mods = new(8);

    // ------------------------------------------------------------------
    // Per packet
    // ------------------------------------------------------------------

    internal static void OnPacket(PlayerInfo info, in InputStruct data, Vector3 prevSyncPos, Vector3 newSyncPos, float now)
    {
        int packedFields = data.packedFields;

        CheckPacketBits(info, in data, now);
        CheckTweaks(info, HeadsetTweaks.Clean((int)data.gtPlayerStatsFlags), now);
        SampleFps(info, data.packedCompetitiveData & 0xFF, now);

        bool movementWarm = info.PacketCount > 1 && now - info.FirstPacketTime >= MovementWarmupSeconds;
        double packetGap = info.LastServerTime >= 0d ? data.serverTimeStamp - info.LastServerTime : -1d;
        info.LastServerTime = data.serverTimeStamp;

        var rig = info.Rig;
        float scale = rig != null ? Mathf.Max(0.05f, rig.scaleFactor) : 1f;

        bool teleported = false;
        if (movementWarm && (packedFields & (TeleportBit | PortalBit)) == 0 && packetGap >= 0d && packetGap <= TeleportMaxPacketGap)
        {
            float allowed = Mathf.Max(TeleportDistance, TeleportPlausibleSpeed * (float)packetGap) * scale;
            float jump = (newSyncPos - prevSyncPos).magnitude;
            if (jump > allowed)
            {
                teleported = true;
                RegisterTeleport(info, jump, now);
                if (IsVanishDrop(newSyncPos - prevSyncPos))
                {
                    info.TeleportUntil = now + VanishLatchSeconds;
                    info.SetFlag(Suspicion.Teleport, ReasonVanished);
                }
            }
        }

        if (movementWarm && newSyncPos.y <= HiddenDepth)
        {
            info.TeleportUntil = now + VanishLatchSeconds;
            info.SetFlag(Suspicion.Teleport, ReasonHidden);
        }

        if (rig != null)
        {
            float scaled = rig.LatestVelocity().magnitude / scale;
            info.SpeedNow = scaled;
            info.SpeedPeak.Add(scaled, now);
        }

        if (movementWarm && !teleported && (packedFields & SpeedExemptMask) == 0 && rig != null)
            SampleSpeed(info, rig.LatestVelocity().magnitude, scale, now);
        else
            info.SpeedStreak = 0;

        MovementCheck.OnPacket(info, in data, newSyncPos,
            !movementWarm || teleported || packetGap < 0d || (packedFields & SpeedExemptMask) != 0, now);
    }

    private static void CheckPacketBits(PlayerInfo info, in InputStruct data, float now)
    {
        string? why = null;
        int competitive = data.packedCompetitiveData & 0xFFFF;

        if ((data.packedFields & 0xFF) != 0)
            why = ReasonPacketFlags;
        else if ((competitive >> 13) != 0)
            why = ReasonCompetitiveBits;
        else if (((competitive >> 8) & 31) >= 30)
            why = ReasonTurnValue;
        else if (((ulong)data.packedGTPlayerStats >> 48) != 0)
            why = ReasonStatsBits;

        if (why == null)
            return;

        info.NonVanillaUntil = now + NonVanillaLatchSeconds;
        info.SetFlag(Suspicion.NonVanillaPacket, why);
    }

    /// <summary>
    /// Headset settings the game says were changed. Flagged once the same ones came with several packets in a row, and
    /// for a while after they stop.
    /// </summary>
    private static void CheckTweaks(PlayerInfo info, int bits, float now)
    {
        if (bits != info.Tweaks)
        {
            info.Tweaks = bits;
            info.Version++;
        }

        int flagged = HeadsetTweaks.Flagged(bits);
        info.TweakStreak = flagged == info.TweakSeen ? info.TweakStreak + 1 : 1;
        info.TweakSeen = flagged;
        if (Settings.FlagAdbTweaks != null && !Settings.FlagAdbTweaks.Value)
        {
            info.TweaksUntil = -1f;   // Evaluate takes the flag away
            return;
        }
        if (flagged == 0 || info.TweakStreak < TweakPackets)
            return;

        info.TweaksUntil = now + TweakLatchSeconds;
        if (info.HasFlag(Suspicion.AdbTweaks) && info.TweakReasonBits == flagged)
            return;
        info.TweakReasonBits = flagged;
        info.SetFlag(Suspicion.AdbTweaks, "Changed: " + HeadsetTweaks.Names(flagged));
    }

    private static void SampleFps(PlayerInfo info, int fps, float now)
    {
        if (now - info.FirstPacketTime < WarmupSeconds)
            return;

        // Zero fps: vanilla only reports 0 after a >2 s frame, during which it sends nothing.
        if (fps == 0)
        {
            if (info.ZeroFpsStart < 0f)
                info.ZeroFpsStart = now;
            info.ZeroFpsRecoverStart = -1f;
        }
        else
        {
            if (info.ZeroFpsRecoverStart < 0f)
                info.ZeroFpsRecoverStart = now;
            if (!info.HasFlag(Suspicion.ZeroFps))
                info.ZeroFpsStart = -1f;
        }

        // Low fps (zero is handled above).
        int threshold = LowFpsThreshold();
        if (fps > 0 && fps < threshold)
        {
            if (info.LastLowFpsStart < 0f)
            {
                info.LastLowFpsStart = now;
                info.LowFpsMin = fps;
            }
            else if (fps < info.LowFpsMin)
            {
                info.LowFpsMin = fps;
            }

            info.LowFpsRecoverStart = -1f;
        }
        else if (fps >= threshold)
        {
            if (info.LowFpsRecoverStart < 0f)
                info.LowFpsRecoverStart = now;
            if (!info.HasFlag(Suspicion.LowFps) && info.LastLowFpsStart >= 0f && now - info.LowFpsRecoverStart >= LowFpsGapTolerance)
                ResetLowFps(info);
        }

        // Bannable fps (at or below the bannable threshold, 60 by default). Zero is handled above.
        int bannable = BannableFpsThreshold();
        if (fps > 0 && fps <= bannable)
        {
            if (info.BannableStart < 0f)
            {
                info.BannableStart = now;
                info.BannableMin = fps;
            }
            else if (fps < info.BannableMin)
            {
                info.BannableMin = fps;
            }

            info.BannableRecoverStart = -1f;
        }
        else if (fps > bannable)
        {
            if (info.BannableRecoverStart < 0f)
                info.BannableRecoverStart = now;
            if (!info.HasFlag(Suspicion.BannableFps) && info.BannableStart >= 0f && now - info.BannableRecoverStart >= LowFpsGapTolerance)
                ResetBannable(info);
        }

        // Packet fps (EMA) vs averaged PlayerStats fps.
        if (fps > 0)
        {
            if (info.FpsEma < 0f)
            {
                info.FpsEma = fps;
            }
            else
            {
                float dt = Mathf.Max(0f, now - info.FpsEmaTime);
                float alpha = 1f - Mathf.Exp(-dt / FpsEmaTimeConstant);
                info.FpsEma += (fps - info.FpsEma) * alpha;
            }

            info.FpsEmaTime = now;
        }

        int stats = Mathf.Min(info.AvgFps, MaxPacketFps);
        bool mismatch = info.FpsEma > 0f && stats > 0 && Mathf.Abs(info.FpsEma - stats) > MismatchDelta;
        if (mismatch)
        {
            if (info.FpsMismatchStart < 0f)
                info.FpsMismatchStart = now;
            info.FpsMismatchRecoverStart = -1f;
        }
        else
        {
            if (info.FpsMismatchRecoverStart < 0f)
                info.FpsMismatchRecoverStart = now;
            if (!info.HasFlag(Suspicion.FpsMismatch))
                info.FpsMismatchStart = -1f;
        }
    }

    /// <summary>One jump straight down by the distance menus hide a rig at.</summary>
    private static bool IsVanishDrop(Vector3 move) =>
        Mathf.Abs(move.y + VanishDrop) <= VanishDropSlack && move.x * move.x + move.z * move.z <= VanishSideways * VanishSideways;

    private static void RegisterTeleport(PlayerInfo info, float jump, float now)
    {
        var times = info.TeleportTimes;
        times[info.TeleportHead] = now;
        info.TeleportHead = (info.TeleportHead + 1) % times.Length;

        int recent = 0;
        for (int i = 0; i < times.Length; i++)
        {
            if (now - times[i] <= TeleportWindowSeconds)
                recent++;
        }

        info.TeleportMaxJump = recent <= 1 ? jump : Mathf.Max(info.TeleportMaxJump, jump);
        if (recent < TeleportsToFlag)
            return;

        info.TeleportUntil = Mathf.Max(info.TeleportUntil, now + TeleportLatchSeconds);
        info.SetFlag(Suspicion.Teleport, $"{recent} jumps in 30s, max {info.TeleportMaxJump:0}m");
    }

    private static void SampleSpeed(PlayerInfo info, float speed, float scale, float now)
    {
        if (speed <= SpeedLimit * scale)
        {
            info.SpeedStreak = 0;
            return;
        }

        info.SpeedStreak++;
        if (info.SpeedStreak < SpeedPackets)
            return;

        info.SpeedUntil = Mathf.Max(info.SpeedUntil, now + SpeedLatchSeconds);
        int shown = Mathf.RoundToInt(speed / scale);
        if (!info.HasFlag(Suspicion.Speed) || shown > info.SpeedReasonValue)
        {
            info.SpeedReasonValue = shown;
            info.SetFlag(Suspicion.Speed, $"Moving {shown} m/s (>{SpeedLimit:0})");
        }
    }

    // ------------------------------------------------------------------
    // Periodic (~4 Hz per player)
    // ------------------------------------------------------------------

    public static void Evaluate(PlayerInfo info, float now)
    {
        if (info == null)
            return;

        bool fresh = info.HasPacket && now - info.LastPacketTime <= StalePacketSeconds;

        EvaluateLowFps(info, now, fresh);
        EvaluateBannableFps(info, now, fresh);
        EvaluateZeroFps(info, now, fresh);
        EvaluateMismatch(info, now, fresh);
        ExpireLatch(info, Suspicion.NonVanillaPacket, info.NonVanillaUntil, now);
        ExpireTeleport(info, now);
        ExpireLatch(info, Suspicion.Speed, info.SpeedUntil, now);
        ExpireLatch(info, Suspicion.Flying, info.FlyingUntil, now);
        ExpireLatch(info, Suspicion.AdbTweaks, info.TweaksUntil, now);
        ExpireLatch(info, Suspicion.FarTag, info.FarTagUntil, now);
        ExpireLatch(info, Suspicion.TagSpam, info.TagSpamUntil, now);
        ExpireLatch(info, Suspicion.NameSpam, info.NameSpamUntil, now);
        ExpireLatch(info, Suspicion.ColorSpam, info.ColorSpamUntil, now);
        ExpireLatch(info, Suspicion.MenuEvent, info.MenuEventUntil, now);
        ExpireLatch(info, Suspicion.DestroyExploit, info.DestroyUntil, now);
        ExpireLatch(info, Suspicion.Attack, info.AttackUntil, now);
        ExpireLatch(info, Suspicion.PropertyHack, info.PropertyHackUntil, now);
        ExpireLatch(info, Suspicion.SoundExploit, info.SoundExploitUntil, now);
        ExpireLatch(info, Suspicion.RpcSpam, info.RpcSpamUntil, now);
        EvaluateLongArms(info, now, fresh);
        EvaluateProperties(info, now);
        EvaluateName(info);
        EvaluateUserId(info, now);
        EvaluateCosmetics(info, now);
    }

    // Staff / special cosmetics (PlayFab item IDs). Names come from the game's catalog when it has them.
    private static readonly string[] RareCosmeticIds = { "LBAAK.", "LBAAD.", "LBAGS.", "LBADE." };
    private static readonly string[] RareCosmeticFallbackNames = { "ADMIN STICK", "ADMIN BADGE", "ILLUSTRATOR BADGE", "FINGER PAINTER BADGE" };
    private const float CosmeticScanInterval = 2f;
    private const float CosmeticGraceSeconds = 8f;

    /// <summary>
    /// Every 2 s: compares the cosmetics the player says they wear (<c>cosmeticSet</c>, client-controlled) with
    /// the game's own ownership check (<c>IsItemAllowed</c>, which uses the server-provided inventory, temporary
    /// and auto-granted items, starter sets and store try-on). Also notes staff cosmetics the account owns.
    /// </summary>
    private static void EvaluateCosmetics(PlayerInfo info, float now)
    {
        if (now < info.NextCosmeticScan)
            return;
        info.NextCosmeticScan = now + CosmeticScanInterval;

        VRRig rig = info.Rig;
        if (rig == null || !rig.InitializedCosmetics || now - info.TrackedSince < CosmeticGraceSeconds || !CosmeticsController.hasInstance)
            return;

        // Wearing something not owned.
        string? unowned = null;
        CosmeticsController.CosmeticItem[]? items = rig.cosmeticSet != null ? rig.cosmeticSet.items : null;
        if (items != null)
        {
            for (int i = 0; i < items.Length; i++)
            {
                CosmeticsController.CosmeticItem item = items[i];
                if (item.isNullItem || string.IsNullOrEmpty(item.itemName) || rig.IsItemAllowed(item.itemName))
                    continue;
                unowned = item.itemName;
                break;
            }
        }
        if (unowned == null)
        {
            info.ClearFlag(Suspicion.CosmeticMod);
            info.CosmeticModItem = null;
        }
        else if (!string.Equals(unowned, info.CosmeticModItem, StringComparison.Ordinal))
        {
            info.CosmeticModItem = unowned;
            info.SetFlag(Suspicion.CosmeticMod, TextUtil.Clean("Wears unowned " + CosmeticName(unowned, unowned), MaxReasonLength));
        }

        // Staff / special cosmetics owned.
        HashSet<string>? owned = rig._playerOwnedCosmetics;
        string? rare = null;
        if (owned != null)
        {
            for (int i = 0; i < RareCosmeticIds.Length; i++)
            {
                if (owned.Contains(RareCosmeticIds[i]))
                {
                    rare = CosmeticName(RareCosmeticIds[i], RareCosmeticFallbackNames[i]);
                    break;
                }
            }
        }
        if (rare == null)
            info.ClearFlag(Suspicion.RareCosmetic);
        else
            info.SetFlag(Suspicion.RareCosmetic, TextUtil.Clean("Owns " + rare, MaxReasonLength));
    }

    private static string CosmeticName(string id, string fallback)
    {
        try
        {
            CosmeticsController.CosmeticItem item = CosmeticsController.instance.GetItemFromDict(id);
            if (!item.isNullItem)
            {
                string name = !string.IsNullOrEmpty(item.overrideDisplayName) ? item.overrideDisplayName : item.displayName;
                if (!string.IsNullOrEmpty(name))
                    return name.ToUpperInvariant();
            }
        }
        catch (Exception ex)
        {
            Log.Once("CheatDetector.CosmeticName", ex);
        }
        return fallback;
    }

    private static void EvaluateLowFps(PlayerInfo info, float now, bool fresh)
    {
        bool flagged = info.HasFlag(Suspicion.LowFps);
        if (flagged)
        {
            if (info.LowFpsRecoverStart >= 0f && now - info.LowFpsRecoverStart >= LowFpsRecoverSeconds)
            {
                info.ClearFlag(Suspicion.LowFps);
                ResetLowFps(info);
                return;
            }

            UpdateLowFpsReason(info, now);
            return;
        }

        if (!fresh || info.LastLowFpsStart < 0f || info.LowFpsRecoverStart >= 0f)
            return;

        if (now - info.LastLowFpsStart >= LowFpsSeconds())
            UpdateLowFpsReason(info, now);
    }

    private static void UpdateLowFpsReason(PlayerInfo info, float now)
    {
        if (info.LastLowFpsStart < 0f)
            return;

        // Freeze the duration while recovering or while packets have stopped.
        float end = info.LowFpsRecoverStart >= 0f ? info.LowFpsRecoverStart : Mathf.Min(now, info.LastPacketTime);
        int secs = Mathf.Max(0, (int)(end - info.LastLowFpsStart));
        int threshold = LowFpsThreshold();
        int min = info.LowFpsMin == int.MaxValue ? 0 : info.LowFpsMin;

        if (info.HasFlag(Suspicion.LowFps) && secs == info.LowFpsReasonSecs && min == info.LowFpsReasonFps && threshold == info.LowFpsReasonThreshold)
            return;

        info.LowFpsReasonSecs = secs;
        info.LowFpsReasonFps = min;
        info.LowFpsReasonThreshold = threshold;
        info.SetFlag(Suspicion.LowFps, $"FPS {min} for {secs}s (<{threshold})");
    }

    private static void ResetLowFps(PlayerInfo info)
    {
        info.LastLowFpsStart = -1f;
        info.LowFpsMin = int.MaxValue;
        info.LowFpsReasonSecs = -1;
        info.LowFpsReasonFps = -1;
    }

    private static void EvaluateBannableFps(PlayerInfo info, float now, bool fresh)
    {
        if (info.HasFlag(Suspicion.BannableFps))
        {
            if (info.BannableRecoverStart >= 0f && now - info.BannableRecoverStart >= LowFpsRecoverSeconds)
            {
                info.ClearFlag(Suspicion.BannableFps);
                ResetBannable(info);
                return;
            }

            UpdateBannableReason(info, now);
            return;
        }

        if (!fresh || info.BannableStart < 0f || info.BannableRecoverStart >= 0f)
            return;

        if (now - info.BannableStart >= LowFpsSeconds())
            UpdateBannableReason(info, now);
    }

    private static void UpdateBannableReason(PlayerInfo info, float now)
    {
        if (info.BannableStart < 0f)
            return;

        float end = info.BannableRecoverStart >= 0f ? info.BannableRecoverStart : Mathf.Min(now, info.LastPacketTime);
        int secs = Mathf.Max(0, (int)(end - info.BannableStart));
        int threshold = BannableFpsThreshold();
        int min = info.BannableMin == int.MaxValue ? 0 : info.BannableMin;

        if (info.HasFlag(Suspicion.BannableFps) && secs == info.BannableReasonSecs && min == info.BannableReasonFps && threshold == info.BannableReasonThreshold)
            return;

        info.BannableReasonSecs = secs;
        info.BannableReasonFps = min;
        info.BannableReasonThreshold = threshold;
        info.SetFlag(Suspicion.BannableFps, $"FPS {min} for {secs}s (<={threshold})");
    }

    private static void ResetBannable(PlayerInfo info)
    {
        info.BannableStart = -1f;
        info.BannableMin = int.MaxValue;
        info.BannableReasonSecs = -1;
        info.BannableReasonFps = -1;
    }

    private static void EvaluateZeroFps(PlayerInfo info, float now, bool fresh)
    {
        if (info.HasFlag(Suspicion.ZeroFps))
        {
            if (info.ZeroFpsRecoverStart >= 0f && now - info.ZeroFpsRecoverStart >= ZeroFpsRecoverSeconds)
            {
                info.ClearFlag(Suspicion.ZeroFps);
                info.ZeroFpsStart = -1f;
            }

            return;
        }

        if (fresh && info.ZeroFpsStart >= 0f && info.ZeroFpsRecoverStart < 0f && now - info.ZeroFpsStart >= ZeroFpsSeconds)
            info.SetFlag(Suspicion.ZeroFps, "FPS 0 while sending packets");
    }

    private static void EvaluateMismatch(PlayerInfo info, float now, bool fresh)
    {
        if (info.HasFlag(Suspicion.FpsMismatch))
        {
            if (info.FpsMismatchRecoverStart >= 0f && now - info.FpsMismatchRecoverStart >= MismatchRecoverSeconds)
            {
                info.ClearFlag(Suspicion.FpsMismatch);
                info.FpsMismatchStart = -1f;
            }

            return;
        }

        if (!fresh || info.FpsMismatchStart < 0f || info.FpsMismatchRecoverStart >= 0f || now - info.FpsMismatchStart < MismatchSeconds)
            return;

        info.FpsMismatchReasonA = Mathf.RoundToInt(info.FpsEma);
        info.FpsMismatchReasonB = Mathf.Min(info.AvgFps, MaxPacketFps);
        info.SetFlag(Suspicion.FpsMismatch, $"Packet {info.FpsMismatchReasonA} vs stats {info.FpsMismatchReasonB} FPS");
    }

    private static void ExpireLatch(PlayerInfo info, Suspicion flag, float until, float now)
    {
        if (info.HasFlag(flag) && now >= until)
            info.ClearFlag(flag);
    }

    private static void ExpireTeleport(PlayerInfo info, float now)
    {
        if (info.HasFlag(Suspicion.Teleport) && now >= info.TeleportUntil)
        {
            info.ClearFlag(Suspicion.Teleport);
            info.TeleportMaxJump = 0f;
        }
    }

    /// <summary>The game's own arm limit plus a margin, never looser than <see cref="LongArmsRatio"/>.</summary>
    private static float LongArmsLimit()
    {
        GorillaLocomotion.GTPlayer? player = GorillaLocomotion.GTPlayer.Instance;
        return player != null ? Mathf.Clamp(player.maxArmLength + LongArmsSlack, LongArmsFloor, LongArmsRatio) : LongArmsRatio;
    }

    private static void EvaluateLongArms(PlayerInfo info, float now, bool fresh)
    {
        var rig = info.Rig;
        if (rig == null || !fresh || now - info.FirstPacketTime < MovementWarmupSeconds)
            return;

        var head = rig.head?.rigTarget;
        var left = rig.leftHand?.rigTarget;
        var right = rig.rightHand?.rigTarget;
        if (head == null || left == null || right == null)
            return;

        // Measure in rig-local space: removes the rig's (zone-dependent) scale.
        var root = rig.transform;
        Vector3 h = root.InverseTransformPoint(head.position);
        float reach = Mathf.Max(
            (root.InverseTransformPoint(left.position) - h).magnitude,
            (root.InverseTransformPoint(right.position) - h).magnitude);
        info.ReachNow = reach;
        info.ReachPeak.Add(reach, now);
        info.ReachMax = Mathf.Max(info.ReachMax, reach);
        float limit = LongArmsLimit();

        bool flagged = info.HasFlag(Suspicion.LongArms);
        if (reach > limit)
        {
            if (info.LongArmsStart < 0f)
                info.LongArmsStart = now;
            info.LongArmsRecoverStart = -1f;

            if (now - info.LongArmsStart < LongArmsSeconds)
                return;

            int shown = Mathf.RoundToInt(reach * 100f);
            if (!flagged || shown >= info.LongArmsReasonCm + 10)
            {
                info.LongArmsReasonCm = shown;
                info.SetFlag(Suspicion.LongArms, $"Reach {reach:0.00}m (>{limit:0.00})");
            }

            return;
        }

        if (info.LongArmsRecoverStart < 0f)
            info.LongArmsRecoverStart = now;

        if (!flagged)
        {
            info.LongArmsStart = -1f;
        }
        else if (now - info.LongArmsRecoverStart >= LongArmsRecoverSeconds)
        {
            info.ClearFlag(Suspicion.LongArms);
            info.LongArmsStart = -1f;
            info.LongArmsReasonCm = -1;
        }
    }

    /// <summary>
    /// Every 2 s: the player's Photon properties. Keys the game never sets are MOD PROPERTIES (named from
    /// <see cref="ModCatalog"/> when known; off with <c>Detection.FlagUnknownProperties</c>). A known cheat menu's key is
    /// CHEAT MENU, and a long list of catalogued mods at once is MOD SPOOF (a menu's mod-checker breaker), in which case
    /// the individual keys mean nothing and CHEAT MENU is not raised.
    /// </summary>
    private static void EvaluateProperties(PlayerInfo info, float now)
    {
        if (now < info.NextPropScan)
            return;
        info.NextPropScan = now + PropScanInterval;

        ExitGames.Client.Photon.Hashtable? props;
        try
        {
            props = info.Player?.GetPlayerRef()?.CustomProperties;
        }
        catch (Exception)
        {
            return; // player ref not available (left / not a PUN player)
        }

        if (props == null)
            return;

        s_unknownKeys.Clear();
        int signature = 17;
        // Typed enumeration uses Dictionary's struct enumerator: no boxed enumerator / DictionaryEntry per entry.
        foreach (KeyValuePair<object, object> entry in (Dictionary<object, object>)props)
        {
            if (entry.Key is not string key || s_knownPlayerProperties.Contains(key))
                continue;
            s_unknownKeys.Add(key);
            signature += key.GetHashCode(); // order independent
        }
        signature ^= s_unknownKeys.Count;
        bool showUnknown = Settings.FlagUnknownProperties is not { Value: false };
        if (signature == info.PropSignature && showUnknown == info.PropShowUnknown)
            return;
        info.PropSignature = signature;
        info.PropShowUnknown = showUnknown;

        if (s_unknownKeys.Count == 0)
        {
            info.PropMods = Array.Empty<PropMod>();
            info.ClearFlag(Suspicion.ModProperties);
            info.ClearFlag(Suspicion.CheatMenu);
            info.ClearFlag(Suspicion.ModSpoof);
            return;
        }

        s_unknownKeys.Sort(StringComparer.Ordinal);
        int catalogued = 0;
        string? cheat = null;
        for (int i = 0; i < s_unknownKeys.Count; i++)
        {
            string key = s_unknownKeys[i];
            if (!ModCatalog.TryName(key, out string name))
                continue;
            catalogued++;
            if (cheat == null && ModCatalog.IsCheatMenu(key))
                cheat = name;
        }
        if (cheat == null && ModCatalog.HasFakeRankSet(s_unknownKeys))
            cheat = ModCatalog.FakeRankMenu;

        info.PropMods = ListMods();
        info.Version++;

        var sb = s_reason;
        if (info.PropsTampered)
        {
            // Someone else edited these properties, so the keys say nothing about this player.
            info.ClearFlag(Suspicion.CheatMenu);
            info.ClearFlag(Suspicion.ModSpoof);
        }
        else if (catalogued >= ModCatalog.SpoofThreshold)
        {
            info.ClearFlag(Suspicion.CheatMenu);
            info.SetFlag(Suspicion.ModSpoof, $"Claims {catalogued} known mods at once");
        }
        else
        {
            info.ClearFlag(Suspicion.ModSpoof);
            if (cheat != null)
                info.SetFlag(Suspicion.CheatMenu, TextUtil.Clean(cheat + " menu property", MaxReasonLength));
            else
                info.ClearFlag(Suspicion.CheatMenu);
        }

        if (!showUnknown)
        {
            info.ClearFlag(Suspicion.ModProperties);
            return;
        }

        // Named mods first, then raw keys, at most three.
        sb.Length = 0;
        sb.Append("Props: ");
        int shown = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < s_unknownKeys.Count && shown < 3; i++)
            {
                bool known = ModCatalog.TryName(s_unknownKeys[i], out string name);
                if (known != (pass == 0))
                    continue;
                if (known && Contains(sb, name))
                    continue;   // two keys of the same mod
                if (shown > 0)
                    sb.Append(", ");
                sb.Append(known ? name : TextUtil.Clean(s_unknownKeys[i], 12));
                shown++;
            }
        }

        if (s_unknownKeys.Count > shown)
            sb.Append(" +").Append(s_unknownKeys.Count - shown);

        info.SetFlag(Suspicion.ModProperties, TextUtil.Clean(sb.ToString(), MaxReasonLength));
    }

    /// <summary>
    /// The mods behind <see cref="s_unknownKeys"/> (sorted), in full: named mods first, one entry each with all its
    /// keys, then the keys no catalogue names. Runs only when a player's keys change.
    /// </summary>
    private static PropMod[] ListMods()
    {
        s_mods.Clear();
        for (int i = 0; i < s_unknownKeys.Count; i++)
        {
            string key = s_unknownKeys[i];
            if (!ModCatalog.TryName(key, out string name))
                continue;
            string shown = TextUtil.Clean(key, MaxKeyLength);
            bool cheat = ModCatalog.IsCheatMenu(key);
            int at = -1;
            for (int m = 0; m < s_mods.Count; m++)
            {
                if (string.Equals(s_mods[m].Name, name, StringComparison.Ordinal))
                {
                    at = m;
                    break;
                }
            }
            if (at < 0)
                s_mods.Add(new PropMod(name, shown, cheat));
            else
                s_mods[at] = new PropMod(name, s_mods[at].Keys + ", " + shown, cheat || s_mods[at].CheatMenu);
        }
        for (int i = 0; i < s_unknownKeys.Count; i++)
        {
            string key = s_unknownKeys[i];
            if (!ModCatalog.TryName(key, out _))
                s_mods.Add(new PropMod(TextUtil.Clean(key, MaxKeyLength), "", false));
        }
        return s_mods.ToArray();
    }

    private static bool Contains(StringBuilder sb, string text) => sb.ToString().IndexOf(text, StringComparison.Ordinal) >= 0;

    private static void EvaluateName(PlayerInfo info)
    {
        string raw = info.RawNickName;
        if (ReferenceEquals(info.BadNameCheckedFor, raw))
            return;
        info.BadNameCheckedFor = raw;

        if (string.IsNullOrEmpty(raw))
        {
            info.ClearFlag(Suspicion.BadName);
            return;
        }

        if (raw.Length > MaxNameLength)
            info.SetFlag(Suspicion.BadName, $"Name is {raw.Length} chars (>{MaxNameLength})");
        else if (!TextUtil.IsAlphaNumeric(raw))
            info.SetFlag(Suspicion.BadName, ReasonNameChars);
        else
            info.ClearFlag(Suspicion.BadName);
    }

    private static void EvaluateUserId(PlayerInfo info, float now)
    {
        var ns = NetworkSystem.Instance;
        bool inRoom = ns != null && ns.InRoom;
        if (inRoom && now - info.TrackedSince >= NoUserIdGraceSeconds && string.IsNullOrEmpty(info.Player?.UserId))
            info.SetFlag(Suspicion.NoUserId, ReasonNoUserId);
        else if (!string.IsNullOrEmpty(info.UserId))
            info.ClearFlag(Suspicion.NoUserId);
    }

    // ------------------------------------------------------------------
    // Events forwarded by PlayerTracker
    // ------------------------------------------------------------------

    private const float NetEventLatchSeconds = 300f;
    private const float NetEventReasonSeconds = 2f;

    /// <summary>
    /// True when a mod-menu event from this player needs a (new) reason: not a repeat of the same event code within two
    /// seconds of the last one, so event spam doesn't rebuild the reason every time.
    /// </summary>
    internal static bool NeedsNetEventReason(PlayerInfo info, Suspicion flag, byte code, float now) =>
        !(info.HasFlag(flag) && info.LastNetEventCode == code && now - info.LastNetEventTime < NetEventReasonSeconds);

    /// <summary>
    /// Another player changed <paramref name="victim"/>'s properties: from now on their mod keys can't be trusted, so
    /// Cheat menu and Mod spoof are dropped and the properties are looked at again on the next scan.
    /// </summary>
    internal static void OnPropsTampered(PlayerInfo victim)
    {
        if (victim.PropsTampered)
            return;
        victim.PropsTampered = true;
        victim.PropSignature = int.MinValue;
        victim.NextPropScan = 0f;
    }

    /// <summary>
    /// A mod-menu network event or destroy exploit from this player (<see cref="MenuEventWatch"/>), latched for five
    /// minutes from the last one. <paramref name="reason"/> null keeps the current reason (see
    /// <see cref="NeedsNetEventReason"/>).
    /// </summary>
    internal static void OnNetEvent(PlayerInfo info, Suspicion flag, byte code, string? reason, float now)
    {
        if (flag == Suspicion.DestroyExploit)
            info.DestroyUntil = now + NetEventLatchSeconds;
        else if (flag == Suspicion.Attack)
            info.AttackUntil = now + NetEventLatchSeconds;
        else if (flag == Suspicion.PropertyHack)
            info.PropertyHackUntil = now + NetEventLatchSeconds;
        else if (flag == Suspicion.SoundExploit)
            info.SoundExploitUntil = now + NetEventLatchSeconds;
        else
            info.MenuEventUntil = now + NetEventLatchSeconds;
        info.LastNetEventCode = code;
        info.LastNetEventTime = now;
        if (reason != null)
            info.SetFlag(flag, TextUtil.Clean(reason, MaxReasonLength));
    }

    /// <summary>The game's rate report: more than 50 calls of one RPC between two of its checks.</summary>
    private const string RateReport = "too many rpc calls! ";

    /// <summary>
    /// The master sends one of these per shared object to a player who joins, more than the game's own limit, so the
    /// game reports the master every time. Sent by anyone else, the game reports that separately.
    /// </summary>
    private const string OwnershipRpc = "SetOwnershipFromMasterClient";

    private const float RpcSpamLatchSeconds = 300f;
    private static readonly string[] RpcSuffixes = { "Shared", "RPC", "Rpc" };

    /// <summary>True for the game's "too many rpc calls" report, which normal players trip in bursts.</summary>
    internal static bool IsRateReport(string? reason) => reason != null && reason.StartsWith(RateReport, StringComparison.Ordinal);

    /// <summary>
    /// The game's own anti-cheat (MonkeAgent.SendReport) reported this player. Rate reports become RPC SPAM
    /// (Suspicious); the rest are validity checks and become GAME REPORT, in plain words.
    /// </summary>
    internal static void OnGameReport(PlayerInfo info, string? reason)
    {
        reason ??= "";
        if (IsRateReport(reason))
        {
            OnRpcSpam(info, reason.Substring(RateReport.Length).Trim());
            return;
        }
        if (info.HasFlag(Suspicion.GameReport) && string.Equals(info.LastGameReportRaw, reason, StringComparison.Ordinal))
            return;
        info.LastGameReportRaw = reason;

        string text = TextUtil.Clean(ExplainReport(reason), MaxReasonLength);
        if (text.Length == 0)
            text = "Reported by game anti-cheat";
        info.SetFlag(Suspicion.GameReport, text);
        Log.Info($"Game anti-cheat report observed for {info.DisplayName} ({info.UserId}): {text}");
    }

    private static void OnRpcSpam(PlayerInfo info, string rpc)
    {
        if (string.Equals(rpc, OwnershipRpc, StringComparison.Ordinal))
            return;
        info.RpcSpamUntil = Time.time + RpcSpamLatchSeconds;
        if (info.HasFlag(Suspicion.RpcSpam) && string.Equals(info.LastRpcSpam, rpc, StringComparison.Ordinal))
            return;
        info.LastRpcSpam = rpc;
        string text = TextUtil.Clean("Spammed " + RpcWords(rpc), MaxReasonLength);
        info.SetFlag(Suspicion.RpcSpam, text);
        Log.Info($"Game anti-cheat rate report for {info.DisplayName} ({info.UserId}): too many '{rpc}' calls");
    }

    /// <summary>An RPC name as words: <c>RPC_PlayHandTapShared</c> → "play hand tap".</summary>
    private static string RpcWords(string rpc)
    {
        string name = rpc;
        if (name.StartsWith("RPC_", StringComparison.Ordinal))
            name = name.Substring(4);
        foreach (string suffix in RpcSuffixes)
        {
            if (name.Length > suffix.Length && name.EndsWith(suffix, StringComparison.Ordinal))
                name = name.Substring(0, name.Length - suffix.Length);
        }
        if (name.Length == 0)
            return "network messages";
        var sb = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (c == '_')
            {
                sb.Append(' ');
                continue;
            }
            if (i > 0 && char.IsUpper(c) && (char.IsLower(name[i - 1]) || (i + 1 < name.Length && char.IsLower(name[i + 1]))))
                sb.Append(' ');
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }

    /// <summary>The game's report texts (some deliberately garbled) in plain words.</summary>
    private static string ExplainReport(string reason)
    {
        const string BadData = "inappropriate tag data being sent ";
        if (reason.StartsWith(BadData, StringComparison.Ordinal))
            return "Sent broken " + reason.Substring(BadData.Length) + " data";
        if (reason.EndsWith(" when they weren't the master client", StringComparison.Ordinal))
            return reason.Replace(" when they weren't the master client", " while not master").Replace("Sent an ", "Sent ");
        return reason.Trim() switch
        {
            "gorvity bisdabled" => "Turned gravity off",
            "jimp 2mcuh." => "Jumped impossibly far",
            "wack rad." => "Impossible arm reach",
            "invlProj" => "Threw an invalid projectile",
            "bad net obj creation" => "Created a bad network object",
            "possible kick attempt" => "Possible kick attempt",
            "evading the name ban" => "Evading a name ban",
            "extremely far tag" => "Tagged from extremely far",
            "invalid RPC stuff" => "Sent an invalid RPC",
            _ => reason,
        };
    }

    /// <summary>The master broadcast a tag by <paramref name="tagger"/> on <paramref name="taggedRig"/>.</summary>
    internal static void OnTag(PlayerInfo tagger, VRRig taggedRig, float now)
    {
        if (RecordEvent(tagger.TagTimes, ref tagger.TagHead, now, TagSpamWindow))
        {
            tagger.TagSpamUntil = now + TagSpamLatchSeconds;
            tagger.SetFlag(Suspicion.TagSpam, $"{tagger.TagTimes.Length} tags within {TagSpamWindow:0.0}s");
        }

        var taggerRig = tagger.Rig;
        if (taggerRig == null || taggedRig == null || !tagger.HasPacket || now - tagger.FirstPacketTime < MovementWarmupSeconds)
            return;

        Vector3 taggedPos = taggedRig.isOfflineVRRig ? taggedRig.transform.position : taggedRig.syncPos;
        float scale = Mathf.Max(0.05f, taggerRig.scaleFactor);
        float limit = TagRange * scale + TagSlack;
        float distance = (taggerRig.syncPos - taggedPos).magnitude;
        if (distance <= limit)
            return;

        // Same rollback test the master uses, with a longer window for our extra latency.
        if (taggerRig.CheckTagDistanceRollback(taggedRig, TagRange + TagSlack, TagRollbackSeconds))
            return;

        tagger.FarTagUntil = now + FarTagLatchSeconds;
        tagger.SetFlag(Suspicion.FarTag, $"Tagged from {distance:0.0}m (max {limit:0.0})");
    }

    /// <summary>The player's nickname changed (not the first time it was seen).</summary>
    internal static void OnNameChanged(PlayerInfo info, float now)
    {
        if (RecordEvent(info.NameChangeTimes, ref info.NameChangeHead, now, NameSpamWindow))
        {
            info.NameSpamUntil = now + NameSpamLatchSeconds;
            info.SetFlag(Suspicion.NameSpam, $"{info.NameChangeTimes.Length} name changes within {NameSpamWindow:0}s");
        }
    }

    /// <summary>The player's colour changed (not the first time it was seen).</summary>
    internal static void OnColorChanged(PlayerInfo info, float now)
    {
        if (RecordEvent(info.ColorChangeTimes, ref info.ColorChangeHead, now, ColorSpamWindow))
        {
            info.ColorSpamUntil = now + ColorSpamLatchSeconds;
            info.SetFlag(Suspicion.ColorSpam, $"{info.ColorChangeTimes.Length} colour changes within {ColorSpamWindow:0}s");
        }
    }

    /// <summary>
    /// Stores <paramref name="now"/> in the ring and returns true when the ring is full of events no older than
    /// <paramref name="window"/> seconds, i.e. ring-size events happened within the window.
    /// </summary>
    private static bool RecordEvent(float[] times, ref int head, float now, float window)
    {
        times[head] = now;
        head = (head + 1) % times.Length;
        float oldest = times[head];   // the slot written longest ago
        return now - oldest <= window;
    }

    // ------------------------------------------------------------------

    private static int LowFpsThreshold() => Settings.LowFpsThreshold?.Value ?? 72;

    private static int BannableFpsThreshold() => Settings.BannableFpsThreshold?.Value ?? 60;

    private static float LowFpsSeconds() => Settings.LowFpsSeconds?.Value ?? 4f;
}
