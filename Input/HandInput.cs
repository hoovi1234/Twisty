using System;
using GorillaLocomotion;
using Twisty.Config;
using UnityEngine;

namespace Twisty.Input;

/// <summary>
/// Thin, allocation-free facade over the game's controller poller and local-player transforms.
/// Call <see cref="Poll"/> from any component that needs input; it is idempotent per frame, so
/// edge flags (<c>*Down</c>) are identical for every reader within the same frame.
/// </summary>
public static class HandInput
{
    /// <summary>Y (left secondary) pressed this frame.</summary>
    public static bool YDown;
    /// <summary>B (right secondary) pressed this frame.</summary>
    public static bool BDown;
    /// <summary>Left trigger crossed the game's press threshold this frame.</summary>
    public static bool LeftTriggerDown;
    /// <summary>Right trigger crossed the game's press threshold this frame.</summary>
    public static bool RightTriggerDown;
    /// <summary>Left trigger held (game hysteresis: press ≥ 0.75, release ≤ 0.65).</summary>
    public static bool LeftTrigger;
    /// <summary>Right trigger held (game hysteresis).</summary>
    public static bool RightTrigger;

    private static int _lastPollFrame = -1;
    private static bool _prevY, _prevB, _prevLeftTrigger, _prevRightTrigger;

    /// <summary>Samples the controller state once per frame and derives edge flags.</summary>
    public static void Poll()
    {
        int frame = Time.frameCount;
        if (frame == _lastPollFrame)
            return;
        _lastPollFrame = frame;

        bool y = false, b = false, lt = false, rt = false;
        try
        {
            ControllerInputPoller? poller = ControllerInputPoller.instance;
            if (poller != null && !InSteamOverlay())
            {
                y = poller.leftControllerSecondaryButton;
                b = poller.rightControllerSecondaryButton;
                lt = poller.leftIndexPressed;
                rt = poller.rightIndexPressed;
            }
        }
        catch (Exception ex)
        {
            Log.Once("HandInput.Poll", ex);
        }

        YDown = y && !_prevY;
        BDown = b && !_prevB;
        LeftTriggerDown = lt && !_prevLeftTrigger;
        RightTriggerDown = rt && !_prevRightTrigger;
        LeftTrigger = lt;
        RightTrigger = rt;

        _prevY = y;
        _prevB = b;
        _prevLeftTrigger = lt;
        _prevRightTrigger = rt;
    }

    /// <summary>Edge flag for the trigger of the given hand (valid after <see cref="Poll"/>).</summary>
    internal static bool TriggerDown(bool left) => left ? LeftTriggerDown : RightTriggerDown;

    /// <summary>Raw tracked controller pose (not collision-constrained). Null when the player isn't spawned.</summary>
    public static Transform? Controller(bool left)
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player == null)
            return null;
        Transform t = player.GetControllerTransform(left);
        return t != null ? t : null;
    }

    /// <summary>Collision-constrained hand follower (matches the visible gorilla hand).</summary>
    public static Transform? HandFollower(bool left)
    {
        GTPlayer? player = GTPlayer.Instance;
        if (player == null)
            return null;
        Transform t = player.GetHandFollower(left);
        return t != null ? t : Controller(left);
    }

    /// <summary>World position of the index fingertip trigger (the point vanilla buttons react to).</summary>
    public static Vector3? FingerTip(bool left)
    {
        GorillaTagger? tagger = GorillaTagger.Instance;
        if (tagger == null)
            return null;
        GameObject tip = left ? tagger.leftHandTriggerCollider : tagger.rightHandTriggerCollider;
        if (tip == null)
            return null;
        return tip.transform.position;
    }

    /// <summary>Head (main camera) transform.</summary>
    public static Transform? Head
    {
        get
        {
            GTPlayer? player = GTPlayer.Instance;
            if (player != null)
            {
                if (player.headCollider != null)
                    return player.headCollider.transform;
                if (player.mainCamera != null)
                    return player.mainCamera.transform;
            }
            Camera? cam = Camera.main;
            return cam != null ? cam.transform : null;
        }
    }

    /// <summary>Local player scale (1 at normal size).</summary>
    internal static float PlayerScale
    {
        get
        {
            GTPlayer? player = GTPlayer.Instance;
            if (player == null)
                return 1f;
            float s = player.scale;
            return s > 0.01f && !float.IsNaN(s) ? s : 1f;
        }
    }

    /// <summary>Plays a short vibration on one controller. No-op when haptics are disabled in settings.</summary>
    public static void Haptic(bool left, float amplitude, float duration)
    {
        try
        {
            if (Settings.HapticsEnabled != null && !Settings.HapticsEnabled.Value)
                return;
            GorillaTagger? tagger = GorillaTagger.Instance;
            if (tagger == null || !tagger.isActiveAndEnabled || ControllerInputPoller.instance == null)
                return;
            tagger.StartVibration(left, Mathf.Clamp01(amplitude), Mathf.Max(0f, duration));
        }
        catch (Exception ex)
        {
            Log.Once("HandInput.Haptic", ex);
        }
    }

    private static bool InSteamOverlay()
    {
        GTPlayer? player = GTPlayer.Instance;
        return player != null && player.inOverlay;
    }
}
