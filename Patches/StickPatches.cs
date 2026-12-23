using System;
using HarmonyLib;
using Twisty.Input;

namespace Twisty.Patches;

/// <summary>
/// The menu's thumbstick cursor borrows one stick. Everything in the game that uses the sticks (turning, gadgets, remote
/// controls) reads the two values the poller stores here, so the borrowed one is taken out right after it is stored, and
/// the other is never touched. See <see cref="HandInput.TakeSticks"/>.
/// </summary>
[HarmonyPatch(typeof(ControllerInputPoller), nameof(ControllerInputPoller.LateUpdate))]
internal static class StickPatch
{
    private static void Postfix(ControllerInputPoller __instance)
    {
        try
        {
            HandInput.TakeSticks(__instance);
        }
        catch (Exception ex)
        {
            Log.Once("patch.sticks", ex);
        }
    }
}
