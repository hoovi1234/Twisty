using System;
using HarmonyLib;
using Twisty.Environment;
using UnityEngine;
using WeatherType = BetterDayNightManager.WeatherType;

namespace Twisty.Patches;

// Harmony patches supporting EnvironmentController (client-side time/weather forcing).
// Each patch lives in its own class so HarmonyPatches.Patch() can apply them independently: if a game update removes
// one target, only that patch is lost. Game-member access sits in separate helper methods called from inside the
// try blocks, so a missing member (JIT-time MissingMemberException) is caught instead of breaking the game method.

/// <summary>
/// <c>OnPlayerJoined</c> is the only place the vanilla manager sends its local time/weather state to the room
/// (subscribed master client only). While we force, run it against the remembered vanilla state, so the room
/// gets exactly what it would get without the mod and our local override never leaks.
/// </summary>
[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.OnPlayerJoined))]
internal static class BetterDayNightManager_OnPlayerJoined_Patch
{
    private static void Prefix(BetterDayNightManager __instance, out EnvironmentController.VanillaViewState __state)
    {
        __state = default;
        try
        {
            if (__instance != null && EnvironmentController.IsForcing)
                __state = EnvironmentController.BeginVanillaView(__instance);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.onPlayerJoined.prefix", ex);
        }
    }

    // Finalizer (not Postfix) so our forced values are put back even if the original throws.
    private static Exception? Finalizer(Exception? __exception, BetterDayNightManager __instance,
        EnvironmentController.VanillaViewState __state)
    {
        try
        {
            if (__state.Active && __instance != null)
                EnvironmentController.EndVanillaView(__instance, in __state);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.onPlayerJoined.finalizer", ex);
        }
        return __exception; // keep vanilla exception semantics
    }
}

/// <summary>
/// Vanilla <c>ChangeMaps</c> only uses the rain skybox when <c>currentSetting != Static</c>. When we force rain the
/// lightmaps are already rainy (uniform weatherCycle), so also show the rain sky in Static mode (forced/room time).
/// </summary>
[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.ChangeMaps))]
internal static class BetterDayNightManager_ChangeMaps_Patch
{
    private static void Postfix(BetterDayNightManager __instance, int fromIndex, int toIndex)
    {
        try
        {
            if (EnvironmentController.ForcingRainVisuals && __instance != null)
                ApplyRainSky(__instance, fromIndex, toIndex);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.changeMaps", ex);
        }
    }

    private static void ApplyRainSky(BetterDayNightManager m, int fromIndex, int toIndex)
    {
        var tex = m.dayNightWeatherSkyboxTextures;
        // Lightning flashes call ChangeMaps with the "lightning" slot (index 10), beyond the 10 skybox entries.
        if (tex == null || fromIndex < 0 || toIndex < 0 || fromIndex >= tex.Length || toIndex >= tex.Length) return;
        var from = tex[fromIndex];
        var to = tex[toIndex];
        if (from == null || to == null) return;
        Shader.SetGlobalTexture(m._GlobalDayNightSkyTex1, from);
        Shader.SetGlobalTexture(m._GlobalDayNightSkyTex2, to);
    }
}

// ---- Intent capture -------------------------------------------------------------------------------------------
// While forcing, the game may legitimately ask for a time/weather (room join reset, master RPC, trigger boxes).
// We record that request as the "vanilla" state so that turning the force off restores precisely what the game
// wanted, even when it happens to equal our forced value (which the Tick drift check cannot see). Observe only:
// the originals always run, and EnvironmentController.Tick re-applies the force afterwards.

[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.SetTimeOfDay))]
internal static class BetterDayNightManager_SetTimeOfDay_Patch
{
    private static void Prefix(BetterDayNightManager __instance, int timeIndex)
    {
        try
        {
            if (EnvironmentController.IsForcing) EnvironmentController.NoteVanillaSetTime(__instance, timeIndex);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.setTimeOfDay", ex);
        }
    }
}

[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.ClearTimeOfDay))]
internal static class BetterDayNightManager_ClearTimeOfDay_Patch
{
    private static void Prefix(BetterDayNightManager __instance)
    {
        try
        {
            if (EnvironmentController.IsForcing) EnvironmentController.NoteVanillaClearTime(__instance);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.clearTimeOfDay", ex);
        }
    }
}

[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.SetFixedWeather))]
internal static class BetterDayNightManager_SetFixedWeather_Patch
{
    private static void Prefix(BetterDayNightManager __instance, WeatherType weather)
    {
        try
        {
            if (EnvironmentController.IsForcing) EnvironmentController.NoteVanillaSetWeather(__instance, weather);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.setFixedWeather", ex);
        }
    }
}

[HarmonyPatch(typeof(BetterDayNightManager), nameof(BetterDayNightManager.ClearFixedWeather))]
internal static class BetterDayNightManager_ClearFixedWeather_Patch
{
    private static void Prefix(BetterDayNightManager __instance)
    {
        try
        {
            if (EnvironmentController.IsForcing) EnvironmentController.NoteVanillaClearWeather(__instance);
        }
        catch (Exception ex)
        {
            Log.Once("patch.dn.clearFixedWeather", ex);
        }
    }
}
