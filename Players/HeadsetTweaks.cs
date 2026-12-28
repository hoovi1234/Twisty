using System.Text;

namespace Twisty.Players;

/// <summary>
/// The headset settings a Quest player has changed over ADB, from the bits the game itself syncs with every rig packet
/// (its <c>SystemProperties</c>). Each bit only says that a setting isn't the default, never its value. The PC version of
/// the game never fills them in, so a PC player always sends 0. Pure code, no engine calls.
/// </summary>
internal static class HeadsetTweaks
{
    private const int SwapInterval = 1 << 0;
    private const int HalfRefresh = 1 << 1;
    private const int GpuLevel = 1 << 2;
    private const int CpuLevel = 1 << 3;
    private const int Headlock = 1 << 4 | 1 << 5 | 1 << 6 | 1 << 7;   // on, and its x, y and z offsets
    private const int PhaseSyncPadding = 1 << 8;
    private const int PhaseSyncDelay = 1 << 9;
    private const int PhaseSyncPrediction = 1 << 10;
    private const int PhaseSync = 1 << 11;
    private const int RefreshRate = 1 << 12;
    private const int PredictionTime = 1 << 13;

    /// <summary>Every bit the game defines; anything else is ignored.</summary>
    private const int Known = (1 << 14) - 1;

    /// <summary>
    /// What can change how a player moves or how their game keeps up. Clock levels, the refresh rate and phase sync on its
    /// own are ordinary performance tuning: shown, never flagged.
    /// </summary>
    private const int Suspicious = SwapInterval | HalfRefresh | Headlock | PhaseSyncPadding | PhaseSyncDelay | Predictions;

    /// <summary>How far ahead the headset guesses where the hands will be ("predictions").</summary>
    private const int Predictions = PredictionTime | PhaseSyncPrediction;

    /// <summary>For a demo bot that plays someone suspicious.</summary>
    internal const int Demo = SwapInterval | PredictionTime;

    internal static int Clean(int bits) => bits & Known;

    internal static int Flagged(int bits) => bits & Suspicious;

    internal static bool ChangesPredictions(int bits) => (bits & Predictions) != 0;

    /// <summary>The changed settings by name, most telling first. Allocates: build it when the bits change.</summary>
    internal static string Names(int bits)
    {
        if (Clean(bits) == 0)
            return "NONE";
        var sb = new StringBuilder(96);
        Add(sb, bits, PredictionTime, "PREDICTION TIME");
        Add(sb, bits, PhaseSyncPrediction, "PHASE SYNC PREDICTION");
        Add(sb, bits, SwapInterval, "SWAP INTERVAL");
        Add(sb, bits, HalfRefresh, "HALF REFRESH");
        Add(sb, bits, Headlock, "HEADLOCK");
        Add(sb, bits, PhaseSyncDelay, "PHASE SYNC DELAY");
        Add(sb, bits, PhaseSyncPadding, "PHASE SYNC PADDING");
        Add(sb, bits, PhaseSync, "PHASE SYNC");
        Add(sb, bits, RefreshRate, "REFRESH RATE");
        Add(sb, bits, GpuLevel, "GPU LEVEL");
        Add(sb, bits, CpuLevel, "CPU LEVEL");
        return sb.ToString();
    }

    private static void Add(StringBuilder sb, int bits, int bit, string name)
    {
        if ((bits & bit) == 0)
            return;
        if (sb.Length > 0)
            sb.Append(", ");
        sb.Append(name);
    }
}
