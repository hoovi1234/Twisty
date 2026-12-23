using System;
using GorillaLocomotion;
using Twisty.Config;
using UnityEngine;
using UnityEngine.XR;
using Valve.VR;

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

    /// <summary>
    /// Whether a bindable controller button is held right now: 0 none, 1 X, 2 A, 3 left stick click,
    /// 4 right stick click (the values of the Recording.Button and Jarvis.Button settings).
    /// </summary>
    internal static bool BindingHeld(int binding)
    {
        if (InSteamOverlay())
            return false;
        ControllerInputPoller? poller = ControllerInputPoller.instance;
        return binding switch
        {
            1 => poller != null && poller.leftControllerPrimaryButton,
            2 => poller != null && poller.rightControllerPrimaryButton,
            3 => StickClick(left: true),
            4 => StickClick(left: false),
            _ => false,
        };
    }

    /// <summary>Label for a button binding value (see <see cref="BindingHeld"/>).</summary>
    internal static string BindingName(int binding) => binding switch
    {
        1 => "X",
        2 => "A",
        3 => "L STICK",
        4 => "R STICK",
        _ => "NONE",
    };

    private const float StickRest = 0.2f;
    private static bool s_leftStickTaken, s_rightStickTaken;
    private static Vector2 s_leftStick, s_rightStick;

    /// <summary>The thumbstick of a controller while the menu's cursor has it (see <see cref="TakeSticks"/>); zero otherwise.</summary>
    internal static Vector2 Stick(bool left) => InSteamOverlay() ? Vector2.zero : left ? s_leftStick : s_rightStick;

    /// <summary>
    /// Runs right after the game has read the thumbsticks: keeps the one the menu's cursor wants, and leaves the game a
    /// centred one. A stick only changes hands while it is centred, so opening or closing the menu while you turn neither
    /// moves the cursor nor turns you.
    /// </summary>
    internal static void TakeSticks(ControllerInputPoller poller)
    {
        UI.TabletController? menu = UI.TabletController.Instance;
        Take(ref poller.leftControllerPrimary2DAxis, ref s_leftStickTaken, ref s_leftStick, menu != null && menu.WantsStick(left: true));
        Take(ref poller.rightControllerPrimary2DAxis, ref s_rightStickTaken, ref s_rightStick, menu != null && menu.WantsStick(left: false));
    }

    private static void Take(ref Vector2 axis, ref bool taken, ref Vector2 kept, bool want)
    {
        if (axis.sqrMagnitude < StickRest * StickRest)
            taken = want;
        kept = taken && want ? axis : Vector2.zero;
        if (taken)
            axis = Vector2.zero;
    }

    private static bool s_steamVrInputFailed;

    /// <summary>
    /// Thumbstick click. The Steam build reads its buttons through SteamVR Input actions, and under SteamVR the
    /// generic XR feature never reports the click, so the game's own joystick-click action comes first and the XR
    /// feature is the fallback for other runtimes.
    /// </summary>
    private static bool StickClick(bool left)
    {
        if (!s_steamVrInputFailed)
        {
            try
            {
                SteamVR_Action_Boolean? action = left ? SteamVR_Actions.gorillaTag_LeftJoystickClick : SteamVR_Actions.gorillaTag_RightJoystickClick;
                if (action != null && action.GetState(SteamVR_Input_Sources.Any))
                    return true;
            }
            catch (Exception ex)
            {
                s_steamVrInputFailed = true;   // no SteamVR Input on this runtime: XR only from now on
                Log.Once("HandInput.SteamVRStickClick", ex);
            }
        }
        InputDevice device = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
        return device.isValid && device.TryGetFeatureValue(CommonUsages.primary2DAxisClick, out bool click) && click;
    }

    /// <summary>Thumbstick click held on the given hand.</summary>
    internal static bool StickHeld(bool left) => !InSteamOverlay() && StickClick(left);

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
