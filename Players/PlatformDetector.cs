using System;
using System.Collections.Generic;
using Photon.Pun;

namespace Twisty.Players;

/// <summary>
/// Best-effort platform detection for remote players.
/// Order of evidence:
/// 1. Photon player property "platform" (session accurate, server stamped, spoofable by modded clients) → Confident.
/// 2. Account inventory markers in VRRig._playerOwnedCosmetics ("S. FIRST LOGIN" → Steam,
///    "FIRST LOGIN"/"game-purchase…" → Oculus PC). Account history, not session → not confident.
/// 3. Weak hints (ranked room platform, fps &gt; 125, ranked sub-tiers), else default Quest (not confident).
/// Pico is only reported when the Photon tag says so; otherwise it is indistinguishable from Quest.
/// </summary>
public static class PlatformDetector
{
    private const string SrcPhoton = "Photon platform property";
    private const string SrcNotInRoom = "not in a room";
    private const string SrcPending = "waiting for cosmetics";
    private const string SrcSteamMarker = "inventory: S. FIRST LOGIN";
    private const string SrcFirstLogin = "inventory: FIRST LOGIN";
    private const string SrcGamePurchase = "inventory: game-purchase";
    private const string SrcRankedRoomPc = "ranked room (PC queue)";
    private const string SrcRankedRoomQuest = "ranked room (Quest queue)";
    private const string SrcHighFps = "fps above 125";
    private const string SrcRankedTiers = "ranked PC tier only";
    private const string SrcDefault = "default (no PC marker)";
    private const string SrcDefaultCollab = "default + Quest-only collab item";

    /// <summary>How long to wait for a player's inventory before falling back to weak hints.</summary>
    private const float CosmeticsWaitSeconds = 15f;

    private const int HighFpsThreshold = 125;

    private enum InventoryVerdict { None, Steam, FirstLogin, GamePurchase, QuestCollab }

    // Inventory scans are expensive (hundreds of items), so cache the verdict per UserId.
    private static readonly Dictionary<string, InventoryVerdict> s_inventoryCache = new(StringComparer.Ordinal);

    public static PlatformResult Detect(VRRig rig, PlayerInfo info)
    {
        if (rig == null || info == null)
            return PlatformResult.Unknown;

        var np = info.Player ?? rig.Creator;
        var ns = NetworkSystem.Instance;
        if (np == null || ns == null || !ns.InRoom)
            return Result(GTPlatform.Unknown, SrcNotInRoom, false);

        // 1) Server-stamped Photon property (live read).
        string tag = "";
        try { tag = ns.GetPlayerPlatform(np) ?? ""; }
        catch (Exception) { /* player ref not ready */ }

        var fromTag = MapTag(tag);
        if (fromTag != GTPlatform.Unknown)
            return Result(fromTag, SrcPhoton, true);

        // 2) Inventory markers (account history).
        string userId = info.UserId;
        if (!TryGetInventoryVerdict(rig, info, userId, out var verdict))
        {
            if (UnityEngine.Time.time - info.TrackedSince < CosmeticsWaitSeconds)
                return Result(GTPlatform.Unknown, SrcPending, false);
            verdict = InventoryVerdict.None;
        }

        switch (verdict)
        {
            case InventoryVerdict.Steam: return Result(GTPlatform.Steam, SrcSteamMarker, false);
            case InventoryVerdict.FirstLogin: return Result(GTPlatform.OculusPC, SrcFirstLogin, false);
            case InventoryVerdict.GamePurchase: return Result(GTPlatform.OculusPC, SrcGamePurchase, false);
        }

        // 3) Weak hints.
        string? roomPlatform = RoomPlatform();
        if (string.Equals(roomPlatform, "PC", StringComparison.OrdinalIgnoreCase))
            return Result(GTPlatform.PC, SrcRankedRoomPc, false);
        if (string.Equals(roomPlatform, "Quest", StringComparison.OrdinalIgnoreCase))
            return Result(GTPlatform.Quest, SrcRankedRoomQuest, false);

        if (info.Fps > HighFpsThreshold)
            return Result(GTPlatform.PC, SrcHighFps, false);

        if (rig._rankedInfoUpdated && rig.currentRankedSubTierPC > 0 && rig.currentRankedSubTierQuest <= 0)
            return Result(GTPlatform.PC, SrcRankedTiers, false);

        return Result(GTPlatform.Quest, verdict == InventoryVerdict.QuestCollab ? SrcDefaultCollab : SrcDefault, false);
    }

    /// <summary>Drops the cached inventory verdict for a user (call on leave or when their inventory reloads).</summary>
    public static void Forget(string userId)
    {
        if (!string.IsNullOrEmpty(userId))
            s_inventoryCache.Remove(userId);
    }

    public static void ClearAll() => s_inventoryCache.Clear();

    /// <summary>Maps a PlatformTagJoin string ("Steam", "PC", "Quest", …) to <see cref="GTPlatform"/>. Allocation free.</summary>
    public static GTPlatform MapTag(string? tag)
    {
        if (string.IsNullOrEmpty(tag))
            return GTPlatform.Unknown;

        tag = tag!.Trim(); // returns the same instance when there is nothing to trim
        if (Eq(tag, "Steam")) return GTPlatform.Steam;
        if (Eq(tag, "PC") || Eq(tag, "OCULUS PC") || Eq(tag, "OculusPC") || Eq(tag, "Rift")) return GTPlatform.OculusPC;
        if (Eq(tag, "Quest") || Eq(tag, "Quest1") || Eq(tag, "Quest2") || Eq(tag, "Quest3") || Eq(tag, "Android")) return GTPlatform.Quest;
        if (Eq(tag, "Pico")) return GTPlatform.Pico;
        if (Eq(tag, "PSVR")) return GTPlatform.PSVR;
        return GTPlatform.Unknown;
    }

    private static bool Eq(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static PlatformResult Result(GTPlatform platform, string source, bool confident) =>
        new() { Platform = platform, Source = source, Confident = confident };

    private static bool TryGetInventoryVerdict(VRRig rig, PlayerInfo info, string userId, out InventoryVerdict verdict)
    {
        bool cacheable = !string.IsNullOrEmpty(userId);
        if (cacheable)
        {
            if (s_inventoryCache.TryGetValue(userId, out verdict))
                return true;
        }
        else if (info.InventoryVerdictCache >= 0)
        {
            // Players without a UserId cannot use the shared per-user cache; keep the verdict on the player instead
            // (cleared when their cosmetics reload) so the inventory is not rescanned at every slow update.
            verdict = (InventoryVerdict)info.InventoryVerdictCache;
            return true;
        }

        verdict = InventoryVerdict.None;
        if (!rig.InitializedCosmetics)
            return false;

        verdict = ScanInventory(rig._playerOwnedCosmetics);
        if (cacheable)
            s_inventoryCache[userId] = verdict;
        else
            info.InventoryVerdictCache = (int)verdict;
        return true;
    }

    private static InventoryVerdict ScanInventory(HashSet<string>? owned)
    {
        if (owned == null || owned.Count == 0)
            return InventoryVerdict.None;

        // Exact IDs first (cheap); fall back to a substring scan for variants.
        if (owned.Contains("S. FIRST LOGIN"))
            return InventoryVerdict.Steam;

        bool firstLogin = owned.Contains("FIRST LOGIN");
        bool gamePurchase = false;
        bool questCollab = owned.Contains("LMAKT.") || owned.Contains("LMALI.") || owned.Contains("LHAGS.");

        foreach (string id in owned)
        {
            if (string.IsNullOrEmpty(id))
                continue;

            if (id.IndexOf("S. FIRST LOGIN", StringComparison.OrdinalIgnoreCase) >= 0)
                return InventoryVerdict.Steam;
            if (!firstLogin && id.IndexOf("FIRST LOGIN", StringComparison.OrdinalIgnoreCase) >= 0)
                firstLogin = true;
            if (!gamePurchase && id.StartsWith("game-purchase", StringComparison.OrdinalIgnoreCase))
                gamePurchase = true;
        }

        if (firstLogin) return InventoryVerdict.FirstLogin;
        if (gamePurchase) return InventoryVerdict.GamePurchase;
        return questCollab ? InventoryVerdict.QuestCollab : InventoryVerdict.None;
    }

    private static string? RoomPlatform()
    {
        var props = PhotonNetwork.CurrentRoom?.CustomProperties;
        if (props == null)
            return null;
        return props.TryGetValue("platform", out object? value) ? value as string : null;
    }
}
