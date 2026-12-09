namespace Twisty.Patches;

public static class HarmonyPatches
{
    private static HarmonyLib.Harmony? _harmonyInstance;

    private static HarmonyLib.Harmony HarmonyInstance => _harmonyInstance ??= new HarmonyLib.Harmony(Constants.Guid);

    public static void Patch() => HarmonyInstance.PatchAll();

    public static void Unpatch() => HarmonyInstance.UnpatchSelf();
}
