using System;
using UnityEngine;

namespace Twisty.Players;

/// <summary>Individual detection signals. A player can carry several at once.</summary>
[Flags]
public enum Suspicion
{
    None = 0,
    LowFps = 1 << 0,
    ZeroFps = 1 << 1,
    FpsMismatch = 1 << 2,
    NonVanillaPacket = 1 << 3,
    Teleport = 1 << 4,
    Speed = 1 << 5,
    LongArms = 1 << 6,
    ModProperties = 1 << 7,
    BadName = 1 << 8,
    NoUserId = 1 << 9,
    GameReport = 1 << 10,
    FarTag = 1 << 11,
    BannableFps = 1 << 12,
    TagSpam = 1 << 13,
    NameSpam = 1 << 14,
    ColorSpam = 1 << 15,
    CosmeticMod = 1 << 16,
    RareCosmetic = 1 << 17,
    MenuEvent = 1 << 18,
    DestroyExploit = 1 << 19,
    CheatMenu = 1 << 20,
    ModSpoof = 1 << 21,
    Attack = 1 << 22,
    PropertyHack = 1 << 23,
    SoundExploit = 1 << 24,
    RpcSpam = 1 << 25,
    Flying = 1 << 26,
    AdbTweaks = 1 << 27,
}

public enum Severity
{
    Clean = 0,
    Info = 1,
    Suspicious = 2,
    Likely = 3,
}

public enum GTPlatform
{
    Unknown,
    Steam,
    OculusPC,
    /// <summary>PC VR, but Steam vs Oculus PC could not be told apart.</summary>
    PC,
    Quest,
    Pico,
    PSVR,
}

public struct PlatformResult
{
    public GTPlatform Platform;

    /// <summary>Human-readable description of where the verdict came from (constant strings, never null after detection).</summary>
    public string Source;

    /// <summary>True only when the verdict comes from the session's Photon "platform" property.</summary>
    public bool Confident;

    public static PlatformResult Unknown => new() { Platform = GTPlatform.Unknown, Source = "", Confident = false };

    /// <summary>Short upper-case label, e.g. "STEAM", "QUEST?" ("?" suffix when not confident). Never allocates.</summary>
    public string Short => Platform switch
    {
        GTPlatform.Steam => Confident ? "STEAM" : "STEAM?",
        GTPlatform.OculusPC => Confident ? "OCULUS PC" : "OCULUS PC?",
        GTPlatform.PC => Confident ? "PC" : "PC?",
        GTPlatform.Quest => Confident ? "QUEST" : "QUEST?",
        GTPlatform.Pico => Confident ? "PICO" : "PICO?",
        GTPlatform.PSVR => Confident ? "PSVR" : "PSVR?",
        _ => "?",
    };

    public bool SameAs(in PlatformResult other) =>
        Platform == other.Platform && Confident == other.Confident && string.Equals(Source, other.Source, StringComparison.Ordinal);

    public override string ToString() => Short;
}

/// <summary>Static metadata about <see cref="Suspicion"/> flags.</summary>
public static class SuspicionInfo
{
    /// <summary>All single flags in bit order (index == bit index).</summary>
    public static readonly Suspicion[] All =
    {
        Suspicion.LowFps, Suspicion.ZeroFps, Suspicion.FpsMismatch, Suspicion.NonVanillaPacket,
        Suspicion.Teleport, Suspicion.Speed, Suspicion.LongArms, Suspicion.ModProperties,
        Suspicion.BadName, Suspicion.NoUserId, Suspicion.GameReport, Suspicion.FarTag,
        Suspicion.BannableFps, Suspicion.TagSpam, Suspicion.NameSpam, Suspicion.ColorSpam,
        Suspicion.CosmeticMod, Suspicion.RareCosmetic, Suspicion.MenuEvent, Suspicion.DestroyExploit,
        Suspicion.CheatMenu, Suspicion.ModSpoof, Suspicion.Attack, Suspicion.PropertyHack,
        Suspicion.SoundExploit, Suspicion.RpcSpam, Suspicion.Flying, Suspicion.AdbTweaks,
    };

    public const int Count = 28;

    public static Severity SeverityOf(Suspicion flag) => flag switch
    {
        Suspicion.BannableFps or Suspicion.ZeroFps or Suspicion.NonVanillaPacket or Suspicion.GameReport
            or Suspicion.MenuEvent or Suspicion.DestroyExploit or Suspicion.CheatMenu or Suspicion.ModSpoof
            or Suspicion.Attack or Suspicion.PropertyHack or Suspicion.SoundExploit => Severity.Likely,
        Suspicion.LowFps or Suspicion.FpsMismatch or Suspicion.Teleport or Suspicion.Speed
            or Suspicion.LongArms or Suspicion.FarTag or Suspicion.TagSpam or Suspicion.NameSpam
            or Suspicion.ColorSpam or Suspicion.CosmeticMod or Suspicion.RpcSpam or Suspicion.Flying
            or Suspicion.AdbTweaks => Severity.Suspicious,
        Suspicion.ModProperties or Suspicion.BadName or Suspicion.NoUserId or Suspicion.RareCosmetic => Severity.Info,
        _ => Severity.Clean,
    };

    public static int ScoreOf(Severity severity) => severity switch
    {
        Severity.Likely => 3,
        Severity.Suspicious => 2,
        Severity.Info => 1,
        _ => 0,
    };

    /// <summary>Short upper-case label for UI lists. Never allocates.</summary>
    public static string Label(Suspicion flag) => flag switch
    {
        Suspicion.LowFps => "LOW FPS",
        Suspicion.ZeroFps => "ZERO FPS",
        Suspicion.FpsMismatch => "FPS MISMATCH",
        Suspicion.NonVanillaPacket => "MODDED PACKET",
        Suspicion.Teleport => "TELEPORT",
        Suspicion.Speed => "SPEED",
        Suspicion.LongArms => "LONG ARMS",
        Suspicion.ModProperties => "MOD PROPERTIES",
        Suspicion.BadName => "ODD NAME",
        Suspicion.NoUserId => "NO USER ID",
        Suspicion.GameReport => "GAME REPORT",
        Suspicion.FarTag => "FAR TAG",
        Suspicion.BannableFps => "BANNABLE FPS",
        Suspicion.TagSpam => "TAG SPAM",
        Suspicion.NameSpam => "NAME SPAM",
        Suspicion.ColorSpam => "COLOUR SPAM",
        Suspicion.CosmeticMod => "COSMETIC MOD",
        Suspicion.RareCosmetic => "RARE COSMETIC",
        Suspicion.MenuEvent => "MENU EVENT",
        Suspicion.DestroyExploit => "DESTROY EXPLOIT",
        Suspicion.CheatMenu => "CHEAT MENU",
        Suspicion.ModSpoof => "MOD SPOOF",
        Suspicion.Attack => "ATTACKING YOU",
        Suspicion.PropertyHack => "PROPERTY HACK",
        Suspicion.SoundExploit => "SOUND EXPLOIT",
        Suspicion.RpcSpam => "RPC SPAM",
        Suspicion.Flying => "FLYING",
        Suspicion.AdbTweaks => "ADB TWEAKS",
        _ => "",
    };

    /// <summary>Plain-language explanation of a flag, for the Inspect page's DETAILS view.</summary>
    public static string Describe(Suspicion flag) => flag switch
    {
        Suspicion.MenuEvent => "Sent a network event that only mod menus use: the admin console, friend or Patreon system, or networked platforms of menus like Pixelyth and Seralyth, or the signed events of ME Universal, a menu for rooted Quest headsets. The normal game never sends these.",
        Suspicion.DestroyExploit => "Told the room to delete another player's rig or objects. The normal game never does this; menus use it to make players vanish (ghost, quarantine).",
        Suspicion.CheatMenu => "The player's properties carry the marker of a known cheat menu (for example Void, Genesis or Orbit). It can be faked, but no normal player has it.",
        Suspicion.PropertyHack => "Changed another player's properties, or the room's game mode without being the master. The normal game only ever changes your own. Menus do this to wipe or fake someone's mods for mod checkers, or to kick players off a map trigger.",
        Suspicion.SoundExploit => "Played a hand-tap sound at a volume the game never sends (it sends 0.33 at most). Menus send 999999 for sound spam and loud sounds; the game turns it down, so you only hear the spam.",
        Suspicion.ModSpoof => "The player claims to run a long list of mods at once. Menus do this with \"break mod checkers\" or a mod spoofer, to drown out tools like this one.",
        Suspicion.Attack => "Tried to lag, crash, deafen or kick you: a flood of network events, spawned objects or fake voice frames, a broken event menus use as a lag or crash gun, fake arcade, zone or block data that freezes or breaks the game, or a guardian grab from far away. Twisty's shield ignored it.",
        Suspicion.BannableFps => "Reported FPS has stayed at or below the bannable limit. A weak or overheating headset can also do this.",
        Suspicion.ZeroFps => "Packets keep arriving while reporting 0 FPS. The normal game cannot send this, so it points to a spoofed or broken client.",
        Suspicion.NonVanillaPacket => "The movement packet has bits set that the normal game never uses. Usually a mod menu. A game update could also cause it.",
        Suspicion.GameReport => "The game's own anti-cheat caught this player sending something invalid: an action only the master or a guardian may send, a possible kick attempt, broken cosmetic or sound data, an evaded name ban. You only see reports your own client made.",
        Suspicion.RpcSpam => "The game's own anti-cheat counted more than 50 network messages of one kind from this player in a moment (the reason names which). Menus spam sounds, doors and effects like this, but a lag spike can bunch up a normal player's messages too, so it is only Suspicious. The burst of ownership updates the master sends when you join is ignored.",
        Suspicion.LowFps => "Reported FPS has stayed below the low-FPS threshold. Lag switches and FPS limiters do this, and so do weak headsets.",
        Suspicion.FpsMismatch => "The per-packet FPS and the averaged FPS disagree for seconds at a time, so one of them is probably faked.",
        Suspicion.Teleport => "Several long position jumps without the game's teleport or portal marker, or hidden far below the map, which is how mod menus make a player invisible. Heavy packet loss can cause false positives.",
        Suspicion.Speed => "Most of their jumps leave faster than the game allows in this mode, or they move faster than normal movement can for several packets in a row. Ropes, boards and being carried are ignored.",
        Suspicion.Flying => "Stayed up in the air, or fell far too slowly, with nothing in reach to hold on to. Fly, low gravity and platform mods do this. If their map differs from yours, a normal player could look like this.",
        Suspicion.AdbTweaks => "Their headset's timing or hand prediction isn't the default. That takes developer mode and ADB, or a tweaking app. Players do it to move or tag better, but some only want smoother play. The game says which settings changed, not to what.",
        Suspicion.LongArms => "A hand is far beyond normal reach from the head for over a second, adjusted for player size.",
        Suspicion.FarTag => "The master accepted a tag from much farther away than a hand can reach, even allowing for lag.",
        Suspicion.TagSpam => "Many tags in a very short time. Tag-aura and tag-all mods do this; a big pile-up rarely gets this many.",
        Suspicion.NameSpam => "The name changed several times within a minute. Name changers in mod menus do this.",
        Suspicion.ColorSpam => "The colour keeps changing many times a second. Rainbow mods do this; the colour buttons on the computer are far slower.",
        Suspicion.CosmeticMod => "Wearing a cosmetic their account does not own. Other players see it hidden, so this is a cosmetic unlocker. A purchase made during this session can also cause it.",
        Suspicion.RareCosmetic => "The account owns a staff or special cosmetic (for example the admin stick or a badge). Ownership comes from the game's servers, so it is real; this is information, not cheating.",
        Suspicion.ModProperties => "The player's room properties contain keys the normal game never uses. Usually other, often harmless, mods.",
        Suspicion.BadName => "The raw name is longer than 12 characters or uses symbols the normal name entry cannot produce.",
        Suspicion.NoUserId => "The player has no account ID in the room, which the normal game always provides.",
        _ => "",
    };

    /// <summary>Bit index of a single flag, or -1 if <paramref name="flag"/> is not exactly one known bit.</summary>
    public static int IndexOf(Suspicion flag)
    {
        int v = (int)flag;
        if (v == 0 || (v & (v - 1)) != 0)
            return -1;

        int index = 0;
        while ((v >>= 1) != 0)
            index++;
        return index < Count ? index : -1;
    }
}

/// <summary>
/// Everything Twisty knows about one remote player. Owned and updated by <see cref="PlayerTracker"/>
/// on the main thread; UI reads it and compares <see cref="Version"/> to know when to refresh.
/// A new instance is created whenever a different player occupies a (pooled) rig.
/// </summary>
public sealed class PlayerInfo
{
    /// <summary>The player's rig; null for a demonstration bot. <see cref="PlayerBody"/> works for both.</summary>
    public VRRig Rig;
    public NetPlayer? Player;

    /// <summary>Set when this is a demonstration bot rather than a player (see <see cref="Bots.BotManager"/>).</summary>
    internal Bots.Bot? Bot;
    public string UserId = "";
    public int ActorNumber;

    /// <summary>Sanitized visible name (alphanumerics, upper-case, rich-text safe).</summary>
    public string DisplayName = "";

    /// <summary>Raw Photon NickName exactly as received (may contain anything; do not render unsanitized).</summary>
    public string RawNickName = "";

    public bool IsMaster;
    public Color PlayerColor;
    public PlatformResult Platform = PlatformResult.Unknown;

    // Net stats
    public bool HasPacket;
    public int PacketCount;
    public float LastPacketTime;

    /// <summary>Latest per-packet FPS (VRRig.fps), -1 until the first packet.</summary>
    public int Fps = -1;

    /// <summary>Averaged FPS from RigContainer.PlayerStats, -1 unknown.</summary>
    public int AvgFps = -1;

    /// <summary>Minimum per-packet FPS over the last ~10 s, -1 unknown.</summary>
    public int MinFps = -1;

    /// <summary>PlayerStats.Ping in ms, -1 unknown.</summary>
    public int Ping = -1;

    /// <summary>The refresh rate their game aims for, -1 unknown. On a PC it is the monitor's, so only headsets show it.</summary>
    public int TargetFps = -1;

    /// <summary>Changed headset settings (<see cref="HeadsetTweaks"/>), -1 until a packet arrives.</summary>
    public int Tweaks = -1;

    /// <summary>True for players whose game never says anything about headset settings.</summary>
    public bool OnPc => Platform.Platform is GTPlatform.Steam or GTPlatform.OculusPC or GTPlatform.PC;

    /// <summary>Their headset's refresh rate for display, or -1 when it isn't known or means nothing (PC).</summary>
    public int HeadsetHz => OnPc || TargetFps <= 0 ? -1 : TargetFps;

    // Detection
    public Suspicion Flags;
    public Severity Level;
    public int Score;

    /// <summary>Incremented whenever any UI-visible value changes.</summary>
    public int Version;

    public float LastLowFpsStart = -1f;

    private readonly string[] _reasons = new string[SuspicionInfo.Count];
    private readonly float[] _nextFlagLog = new float[SuspicionInfo.Count];

    public PlayerInfo(VRRig rig, NetPlayer? player)
    {
        Rig = rig;
        Player = player;
        for (int i = 0; i < _reasons.Length; i++)
            _reasons[i] = "";
        for (int i = 0; i < FpsBucketSecond.Length; i++)
            FpsBucketSecond[i] = int.MinValue;
    }

    /// <summary>Reason text for an active flag, or "" when the flag is not set.</summary>
    public string GetReason(Suspicion flag)
    {
        int i = SuspicionInfo.IndexOf(flag);
        return i >= 0 && (Flags & flag) != 0 ? _reasons[i] : "";
    }

    /// <summary>Sets a single flag with its reason. Bumps <see cref="Version"/> only if something changed.</summary>
    public void SetFlag(Suspicion flag, string reason)
    {
        int i = SuspicionInfo.IndexOf(flag);
        if (i < 0)
            return;

        reason ??= "";
        bool wasSet = (Flags & flag) != 0;
        if (wasSet && string.Equals(_reasons[i], reason, StringComparison.Ordinal))
            return;

        _reasons[i] = reason;
        Flags |= flag;
        if (!wasSet)
        {
            RecomputeSeverity();
            LogFlag(i, flag, reason);
        }
        Version++;
    }

    public void ClearFlag(Suspicion flag)
    {
        if ((Flags & flag) == 0)
            return;

        Flags &= ~flag;
        int i = SuspicionInfo.IndexOf(flag);
        if (i >= 0)
            _reasons[i] = "";
        RecomputeSeverity();
        Version++;
    }

    /// <summary>Writes a newly raised flag to the log, at most once a minute per flag.</summary>
    private void LogFlag(int index, Suspicion flag, string reason)
    {
        if (Bot != null)
            return;     // the log is about real players
        float now = Time.realtimeSinceStartup;
        if (now < _nextFlagLog[index])
            return;
        _nextFlagLog[index] = now + 60f;
        Log.Info($"[Flag] {DisplayName}: {SuspicionInfo.Label(flag)}: {reason}");
    }

    public bool HasFlag(Suspicion flag) => (Flags & flag) != 0;

    private void RecomputeSeverity()
    {
        var level = Severity.Clean;
        int score = 0;
        var all = SuspicionInfo.All;
        for (int i = 0; i < all.Length; i++)
        {
            if ((Flags & all[i]) == 0)
                continue;
            var s = SuspicionInfo.SeverityOf(all[i]);
            if (s > level)
                level = s;
            score += SuspicionInfo.ScoreOf(s);
        }

        Level = level;
        Score = score;
    }

    // ------------------------------------------------------------------
    // Internal state for PlayerTracker / CheatDetector / PlatformDetector
    // ------------------------------------------------------------------

    internal int SeenFrame;
    internal float TrackedSince;
    internal float FirstPacketTime = -1f;
    internal bool PlatformDirty = true;
    internal int InventoryVerdictCache = -1;   // PlatformDetector verdict for players without a UserId; -1 = none
    internal string? LastVisibleName;
    internal string? LastNickName;

    // Rolling 10 s minimum of per-packet fps: one bucket per whole second.
    internal readonly int[] FpsBucketMin = new int[10];
    internal readonly int[] FpsBucketSecond = new int[10];

    // Low FPS
    internal int LowFpsMin = int.MaxValue;
    internal float LowFpsRecoverStart = -1f;
    internal int LowFpsReasonFps = -1;
    internal int LowFpsReasonSecs = -1;
    internal int LowFpsReasonThreshold = -1;

    // Bannable FPS (at or below Settings.BannableFpsThreshold)
    internal float BannableStart = -1f;
    internal float BannableRecoverStart = -1f;
    internal int BannableMin = int.MaxValue;
    internal int BannableReasonFps = -1;
    internal int BannableReasonSecs = -1;
    internal int BannableReasonThreshold = -1;

    // Zero FPS
    internal float ZeroFpsStart = -1f;
    internal float ZeroFpsRecoverStart = -1f;

    // FPS mismatch
    internal float FpsEma = -1f;
    internal float FpsEmaTime;
    internal float FpsMismatchStart = -1f;
    internal float FpsMismatchRecoverStart = -1f;
    internal int FpsMismatchReasonA = -1;
    internal int FpsMismatchReasonB = -1;

    // Non-vanilla packet bits
    internal float NonVanillaUntil = -1f;

    // Headset settings changed over ADB
    internal int TweakStreak;
    internal int TweakSeen;
    internal int TweakReasonBits;
    internal float TweaksUntil = -1f;

    // Teleport
    internal readonly float[] TeleportTimes = { -999f, -999f, -999f, -999f };
    internal int TeleportHead;
    internal float TeleportUntil = -1f;
    internal float TeleportMaxJump;
    internal double LastServerTime = -1d;

    // Speed
    internal int SpeedStreak;
    internal float SpeedUntil = -1f;
    internal int SpeedReasonValue = -1;

    // Movement compared with the game's rules (MovementCheck)
    internal readonly FlightTracker Flight = new();
    internal bool NearSurface;
    internal Vector3 LastSurface;
    internal float MoveExemptUntil = -1f;
    internal float FastFallUntil = -1f;
    internal float JumpLimitHeld;
    internal float JumpLimitHeldUntil = -1f;
    internal byte JumpHistory;
    internal readonly float[] FastJumpTimes = { -999f, -999f, -999f, -999f, -999f };
    internal int FastJumpHead;
    internal float LastHover = -999f;
    internal float FlyingUntil = -1f;
    internal int JumpCount;
    internal int HoverCount;
    internal float JumpFastest;
    internal float JumpFastestLimit;
    internal float ReachMax;

    // Long arms
    internal float LongArmsStart = -1f;
    internal float LongArmsRecoverStart = -1f;
    internal int LongArmsReasonCm = -1;

    // Custom properties
    internal float NextPropScan;
    internal int PropSignature;
    internal bool PropShowUnknown;
    /// <summary>
    /// Every mod behind <see cref="Suspicion.ModProperties"/>, in full (the flag's reason is a short summary): named
    /// mods first, one entry each, then keys no catalogue names. DETAILS shows one per page.
    /// </summary>
    internal PropMod[] PropMods = Array.Empty<PropMod>();

    // Name
    internal string? BadNameCheckedFor;

    // Game report
    internal string? LastGameReportRaw;

    // Far tag
    internal float FarTagUntil = -1f;

    // Rate-based detections: recent event times (ring buffers) and latch expiry.
    internal readonly float[] TagTimes = { -999f, -999f, -999f, -999f };
    internal int TagHead;
    internal float TagSpamUntil = -1f;
    internal readonly float[] NameChangeTimes = { -999f, -999f, -999f };
    internal int NameChangeHead;
    internal float NameSpamUntil = -1f;
    internal readonly float[] ColorChangeTimes = { -999f, -999f, -999f, -999f, -999f, -999f, -999f, -999f, -999f, -999f };
    internal int ColorChangeHead;
    internal float ColorSpamUntil = -1f;

    // Network events from mod menus, and destroy exploits (latched).
    internal float MenuEventUntil = -1f;
    internal float DestroyUntil = -1f;
    internal float AttackUntil = -1f;
    internal float PropertyHackUntil = -1f;
    internal float SoundExploitUntil = -1f;
    internal float RpcSpamUntil = -1f;
    internal string? LastRpcSpam;

    /// <summary>
    /// Another player changed this player's properties (<see cref="MenuEventWatch"/>), so their mod keys may have been
    /// planted or wiped: Cheat menu and Mod spoof are not raised from them for the rest of the room.
    /// </summary>
    internal bool PropsTampered;
    internal byte LastNetEventCode;
    internal float LastNetEventTime = -999f;

    // Cosmetics scan.
    internal float NextCosmeticScan;
    internal string? CosmeticModItem;

    /// <summary>Latest synced speed, m/s scaled to normal player size (-1 until a packet arrives).</summary>
    public float SpeedNow = -1f;
    /// <summary>Highest scaled speed in the last 10 s.</summary>
    public readonly PeakWindow SpeedPeak = new();
    /// <summary>Latest hand reach from the head, metres at normal player size (-1 until measured).</summary>
    public float ReachNow = -1f;
    /// <summary>Highest reach in the last 10 s.</summary>
    public readonly PeakWindow ReachPeak = new();
}

/// <summary>Maximum of a value over the last ~10 s, kept in ten one-second buckets. No allocations.</summary>
public sealed class PeakWindow
{
    private readonly float[] _max = new float[10];
    private readonly int[] _second = { -1, -1, -1, -1, -1, -1, -1, -1, -1, -1 };

    public void Add(float value, float now)
    {
        int sec = (int)now;
        int i = sec % _max.Length;
        if (_second[i] != sec)
        {
            _second[i] = sec;
            _max[i] = value;
        }
        else if (value > _max[i])
        {
            _max[i] = value;
        }
    }

    /// <summary>Peak over the last 10 s, or -1 when nothing was recorded.</summary>
    public float Get(float now)
    {
        int sec = (int)now;
        float best = -1f;
        for (int i = 0; i < _max.Length; i++)
        {
            if (_second[i] >= 0 && sec - _second[i] < _max.Length && _max[i] > best)
                best = _max[i];
        }
        return best;
    }
}

/// <summary>One mod found in a player's properties: a catalogued mod with its keys, or a key no catalogue names.</summary>
internal readonly struct PropMod
{
    /// <summary>The mod's name, or the key itself when it isn't catalogued.</summary>
    public readonly string Name;
    /// <summary>The mod's keys, comma-separated; "" for a key no catalogue names.</summary>
    public readonly string Keys;
    public readonly bool CheatMenu;

    public PropMod(string name, string keys, bool cheatMenu)
    {
        Name = name;
        Keys = keys;
        CheatMenu = cheatMenu;
    }

    public bool Known => Keys.Length > 0;
}
