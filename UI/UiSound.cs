using System;
using Twisty.Config;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Soft UI sounds for the menu, its pointers and the hand camera: a tick on hover, a click on press, and one each for
/// opening and closing, in the current style's own set (<see cref="SoundArt"/>). Each is synthesised the first time it is
/// needed (no assets) and played on one 2D <see cref="AudioSource"/>, quietly. Local only; <c>Tablet.UiSounds</c> turns
/// them off.
/// </summary>
internal static class UiSound
{
    private const int CueCount = 4;
    private const int StyleCount = 3;
    private const float MinHoverGap = 0.045f;

    private static readonly AudioClip?[] s_clips = new AudioClip?[StyleCount * CueCount];
    private static AudioSource? s_source;
    private static bool s_failed;
    private static float s_lastHover;

    private static bool On => !s_failed && (Settings.UiSounds == null || Settings.UiSounds.Value);

    public static void Hover()
    {
        float now = Time.unscaledTime;
        if (now - s_lastHover < MinHoverGap)
            return;
        s_lastHover = now;
        Play(UiCue.Hover);
    }

    public static void Click() => Play(UiCue.Click);

    public static void Open() => Play(UiCue.Open);

    public static void Close() => Play(UiCue.Close);

    private static void Play(UiCue cue)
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
            UiStyle style = GlassTheme.Style;
            ref AudioClip? clip = ref s_clips[(int)style * CueCount + (int)cue];
            if (clip == null)
                clip = Clip("TwistyUi" + style + cue, SoundArt.Make(style, cue));
            s_source.PlayOneShot(clip, SoundArt.Volume(style, cue));
        }
        catch (Exception ex)
        {
            s_failed = true;
            Log.Once("UiSound.Play", ex);
        }
    }

    private static AudioClip Clip(string name, float[] samples)
    {
        int read = 0;
        return AudioClip.Create(name, samples.Length, 1, SoundArt.Rate, false, data =>
        {
            for (int i = 0; i < data.Length; i++)
                data[i] = read < samples.Length ? samples[read++] : 0f;
        });
    }
}
