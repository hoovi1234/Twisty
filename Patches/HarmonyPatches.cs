using System;
using HarmonyLib;

namespace Twisty.Patches;

/// <summary>
/// Applies every <c>[HarmonyPatch]</c> class in this assembly.
/// Unlike <c>Harmony.PatchAll()</c>, each patch class is processed on its own, so a single
/// missing/renamed game method only disables that one patch instead of all of them.
/// </summary>
public static class HarmonyPatches
{
    private static Harmony? s_harmony;

    public static bool IsPatched => s_harmony != null;

    public static void Patch()
    {
        if (s_harmony != null)
            return;

        s_harmony = new Harmony(Constants.Guid);
        var assembly = typeof(HarmonyPatches).Assembly;

        int applied = 0, failed = 0;
        foreach (var type in AccessTools.GetTypesFromAssembly(assembly))
        {
            try
            {
                var patched = s_harmony.CreateClassProcessor(type).Patch();
                if (patched is { Count: > 0 })
                    applied++;
            }
            catch (Exception ex)
            {
                failed++;
                Log.Warn($"Harmony patch class {type.FullName} failed and was skipped: {ex.GetBaseException().Message}");
            }
        }

        if (failed == 0)
            Log.Info($"Applied {applied} Harmony patch class(es).");
        else
            Log.Warn($"Applied {applied} Harmony patch class(es); {failed} failed (see warnings above).");
    }

    public static void Unpatch()
    {
        s_harmony?.UnpatchSelf();
        s_harmony = null;
    }
}
