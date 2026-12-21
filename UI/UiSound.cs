using System;
using Twisty.Config;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Soft UI sounds for the floating menu and the laser: a glassy tick on hover, a click on press, a rising "bloop"
/// when the menu opens and a falling one when it closes. All four are synthesised once (no assets) and played on one
/// 2D <see cref="AudioSource"/>, quietly. Local only; <c>Tablet.UiSounds</c> turns them off.
/// </summary>
internal static class UiSound
{
    private const int Rate = 44100;
    private const float MinHoverGap = 0.045f;

    private static AudioSource? s_source;
    private static AudioClip? s_hover, s_click, s_open, s_close;
    private static bool s_failed;
    private static float s_lastHover;

    private static bool On => !s_failed && (Settings.UiSounds == null || Settings.UiSounds.Value);

    public static void Hover()
    {
        float now = Time.unscaledTime;
        if (now - s_lastHover < MinHoverGap)
            return;
        s_lastHover = now;
        Play(ref s_hover, 0, 0.18f);
    }

    public static void Click() => Play(ref s_click, 1, 0.45f);

    public static void Open() => Play(ref s_open, 2, 0.38f);

    public static void Close() => Play(ref s_close, 3, 0.3f);

    private static void Play(ref AudioClip? clip, int kind, float volume)
    {
        if (!On)
            return;
        try
        {
            if (s_source == null)
            {
                var go = new GameObject("TwistyUiSound");
                UnityEngine.Object.DontDestroyOnLoad(go);
                s_source = go.AddComponent<AudioSource>();
                s_source.playOnAwake = false;
                s_source.spatialBlend = 0f;
                s_source.priority = 64;
            }
            clip ??= Make(kind);
            s_source.PlayOneShot(clip, volume);
        }
        catch (Exception ex)
        {
            s_failed = true;
            Log.Once("UiSound.Play", ex);
        }
    }

    private static AudioClip Make(int kind)
    {
        float seconds = kind switch { 0 => 0.035f, 1 => 0.07f, 2 => 0.2f, _ => 0.15f };
        int n = Mathf.CeilToInt(Rate * seconds);
        var samples = new float[n];
        float phase = 0f, phase2 = 0f;
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)Rate;
            float u = t / seconds;
            float freq, env, s;
            switch (kind)
            {
                case 0:   // hover: a tiny high glass tick
                    freq = 2600f;
                    env = Mathf.Min(1f, t * 2000f) * Mathf.Exp(-t * 140f);
                    phase += freq / Rate;
                    s = Mathf.Sin(phase * 2f * Mathf.PI) * env * 0.6f;
                    break;
                case 1:   // click: a short pitched tap with a soft body
                    freq = Mathf.Lerp(1500f, 900f, Mathf.Sqrt(u));
                    env = Mathf.Min(1f, t * 3000f) * Mathf.Exp(-t * 70f);
                    phase += freq / Rate;
                    phase2 += freq * 2.01f / Rate;
                    s = (Mathf.Sin(phase * 2f * Mathf.PI) * 0.8f + Mathf.Sin(phase2 * 2f * Mathf.PI) * 0.2f) * env;
                    break;
                case 2:   // open: rising bubble
                    freq = Mathf.Lerp(420f, 1180f, u * u * (3f - 2f * u));
                    env = Mathf.Min(1f, t * 120f) * Mathf.Pow(1f - u, 1.6f);
                    phase += freq / Rate;
                    phase2 += freq * 1.5f / Rate;
                    s = (Mathf.Sin(phase * 2f * Mathf.PI) * 0.75f + Mathf.Sin(phase2 * 2f * Mathf.PI) * 0.25f) * env;
                    break;
                default:  // close: falling bubble
                    freq = Mathf.Lerp(980f, 380f, u);
                    env = Mathf.Min(1f, t * 160f) * Mathf.Pow(1f - u, 2f);
                    phase += freq / Rate;
                    s = Mathf.Sin(phase * 2f * Mathf.PI) * env * 0.8f;
                    break;
            }
            samples[i] = s;
        }

        int read = 0;
        string name = kind switch { 0 => "TwistyUiHover", 1 => "TwistyUiClick", 2 => "TwistyUiOpen", _ => "TwistyUiClose" };
        return AudioClip.Create(name, n, 1, Rate, false, data =>
        {
            for (int i = 0; i < data.Length; i++)
                data[i] = read < samples.Length ? samples[read++] : 0f;
        });
    }
}
