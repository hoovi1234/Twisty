using Photon.Realtime;
using Twisty.Players;

namespace Twisty.Protection;

/// <summary>
/// Zone data guard. When you enter a zone with shared objects, the player running it sends you its state in pieces:
/// <c>GameEntityManager.SendTableDataRPC</c> (custom maps, Ghost Reactor, Super Infection) and
/// <c>BuilderTableNetworking.SendTableDataRPC</c> (Monke Blocks). Menus send made-up data through both ("Crash On Join",
/// "Monke Blocks Crash").
/// <list type="bullet">
/// <item>Zone state: the game accepts an announced size of up to 307200 bytes but receives into a 15360 byte buffer, so a
/// larger one overruns it: the copy throws and the zone never finishes loading.</item>
/// <item>Blocks: the game never sends a piece over 1000 bytes, and ignores one itself. It is dropped here too, so that
/// the sender is flagged.</item>
/// </list>
/// Only sizes the game can't send are dropped, so real zone data always gets through.
/// </summary>
internal static class ZoneDataGuard
{
    internal const string WhyZone = "Zone crash: fake zone data";
    internal const string WhyBlocks = "Monke Blocks crash: fake block data";
    private const string FlagZone = "Sent fake zone data (crash on join)";
    private const string FlagBlocks = "Sent fake block data (blocks crash)";

    /// <summary>Not Photon codes: tell the flag's repeat check this was zone or block data.</summary>
    private const byte ZoneCode = 0xF6, BlocksCode = 0xF7;

    /// <summary>The game's buffer is 15360 bytes; the slack covers compression overhead on a full one.</summary>
    private const int MaxZoneBytes = 16384;

    /// <summary><c>BuilderTableNetworking.MAX_TABLE_CHUNK_BYTES</c>.</summary>
    private const int MaxBlockPieceBytes = 1000;

    /// <summary>False to drop a piece of zone state.</summary>
    internal static bool AllowZone(int totalBytes, Player? sender) =>
        totalBytes <= MaxZoneBytes || Drop(sender, ZoneCode, WhyZone, FlagZone);

    /// <summary>False to drop a piece of the Monke Blocks table.</summary>
    internal static bool AllowBlocks(byte[]? bytes, Player? sender) =>
        bytes == null || bytes.Length <= MaxBlockPieceBytes || Drop(sender, BlocksCode, WhyBlocks, FlagBlocks);

    private static bool Drop(Player? sender, byte code, string why, string flag)
    {
        if (!Shield.BadEvents || sender == null || sender.IsLocal)
            return true;
        Shield.Note(why, sender.ActorNumber);
        MenuEventWatch.Flag(sender.ActorNumber, Suspicion.Attack, code, flag);
        return false;
    }
}
