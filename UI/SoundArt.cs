using System;

namespace Twisty.UI;

/// <summary>What a UI sound is for.</summary>
internal enum UiCue { Hover, Click, Open, Close }

/// <summary>
/// The UI sounds, synthesised, one set per style: Twisty's are glass (ticks and bubbles), Sakuraa's are plucked strings
/// from its pentatonic scale, and Wood's are knocks on a block of wood. Pure maths with no engine calls, so they can be
/// rendered to files and measured outside the game: do that when changing them, and keep the sets about equally loud.
/// </summary>
internal static class SoundArt
{
    public const int Rate = 44100;

    /// <summary>One mono sound, within -1..1.</summary>
    public static float[] Make(UiStyle style, UiCue cue) => style switch
    {
        UiStyle.Sakuraa => Strings(cue),
        UiStyle.Wood => Knocks(cue),
        _ => Glass(cue),
    };

    // How loud each is played, by style and cue (0..1). Short knocks need more than ringing glass to sound as loud.
    private static readonly float[] s_volumes =
    {
        0.18f, 0.45f, 0.38f, 0.30f,
        0.15f, 0.40f, 0.48f, 0.54f,
        0.30f, 0.72f, 0.58f, 0.64f,
    };

    public static float Volume(UiStyle style, UiCue cue) => s_volumes[(int)style * 4 + (int)cue];

    // ------------------------------------------------------------------ Twisty: glass

    private static float[] Glass(UiCue cue)
    {
        double seconds = cue switch { UiCue.Hover => 0.035, UiCue.Click => 0.07, UiCue.Open => 0.2, _ => 0.15 };
        var samples = new float[(int)Math.Ceiling(Rate * seconds)];
        double phase = 0, phase2 = 0;
        for (int i = 0; i < samples.Length; i++)
        {
            double t = i / (double)Rate, u = t / seconds;
            double freq, env, s;
            switch (cue)
            {
                case UiCue.Hover:   // a tiny high glass tick
                    env = Math.Min(1, t * 2000) * Math.Exp(-t * 140);
                    phase += 2600.0 / Rate;
                    s = Sine(phase) * env * 0.6;
                    break;
                case UiCue.Click:   // a short pitched tap with a soft body
                    freq = 1500 - 600 * Math.Sqrt(u);
                    env = Math.Min(1, t * 3000) * Math.Exp(-t * 70);
                    phase += freq / Rate;
                    phase2 += freq * 2.01 / Rate;
                    s = (Sine(phase) * 0.8 + Sine(phase2) * 0.2) * env;
                    break;
                case UiCue.Open:    // a rising bubble
                    freq = 420 + 760 * u * u * (3 - 2 * u);
                    env = Math.Min(1, t * 120) * Math.Pow(1 - u, 1.6);
                    phase += freq / Rate;
                    phase2 += freq * 1.5 / Rate;
                    s = (Sine(phase) * 0.75 + Sine(phase2) * 0.25) * env;
                    break;
                default:            // a falling bubble
                    freq = 980 - 600 * u;
                    env = Math.Min(1, t * 160) * Math.Pow(1 - u, 2);
                    phase += freq / Rate;
                    s = Sine(phase) * env * 0.8;
                    break;
            }
            samples[i] = (float)s;
        }
        return samples;
    }

    // ------------------------------------------------------------------ Sakuraa: plucked strings

    // The notes: E5, A5, B5, C6, E6 (the "in" scale koto tunes use), and E7 for the hover tick.
    private const double E5 = 659.26, A5 = 880.00, B5 = 987.77, C6 = 1046.50, E6 = 1318.51, E7 = 2637.02;

    private static float[] Strings(UiCue cue)
    {
        switch (cue)
        {
            case UiCue.Hover:
            {
                float[] s = Silence(0.07);
                Pluck(s, 0, E7, 0.5, 2.6);
                return Finish(s, 0.42);
            }
            case UiCue.Click:
            {
                float[] s = Silence(0.17);
                Pluck(s, 0, B5, 0.8, 1.7);
                Pluck(s, 0.032, E6, 0.7, 1.7);
                return Finish(s, 0.72);
            }
            case UiCue.Open:
            {
                float[] s = Silence(0.42);
                Pluck(s, 0, E5, 0.7, 1);
                Pluck(s, 0.05, A5, 0.7, 1);
                Pluck(s, 0.10, C6, 0.7, 1);
                Pluck(s, 0.15, E6, 0.8, 1);
                return Finish(s, 0.62);
            }
            default:
            {
                float[] s = Silence(0.32);
                Pluck(s, 0, E6, 0.7, 1.25);
                Pluck(s, 0.05, B5, 0.7, 1.25);
                Pluck(s, 0.10, E5, 0.8, 1.25);
                return Finish(s, 0.66);
            }
        }
    }

    /// <summary>One string: a bright start whose overtones die away first. <paramref name="damp"/> shortens it.</summary>
    private static void Pluck(float[] s, double at, double freq, double level, double damp)
    {
        Ring(s, at, freq, level * 0.72, 13 * damp, 1800);
        Ring(s, at, freq * 2.003, level * 0.30, 24 * damp, 1800);
        Ring(s, at, freq * 3.011, level * 0.15, 42 * damp, 1800);
        Ring(s, at, freq * 4.026, level * 0.07, 70 * damp, 1800);
    }

    // ------------------------------------------------------------------ Wood: knocks

    private static float[] Knocks(UiCue cue)
    {
        switch (cue)
        {
            case UiCue.Hover:
            {
                float[] s = Silence(0.035);
                Knock(s, 0, 1450, 0.6, 2.6, 0.20, 11);
                return Finish(s, 0.50);
            }
            case UiCue.Click:
            {
                float[] s = Silence(0.12);
                Knock(s, 0, 640, 1, 1, 0.35, 23);
                Ring(s, 0, 205, 0.5, 42, 900);   // the body of the block
                return Finish(s, 0.95);
            }
            case UiCue.Open:
            {
                float[] s = Silence(0.21);
                Knock(s, 0, 500, 0.8, 0.9, 0.25, 37);
                Knock(s, 0.075, 760, 1, 0.9, 0.25, 51);
                return Finish(s, 0.92);
            }
            default:
            {
                float[] s = Silence(0.22);
                Knock(s, 0, 660, 0.75, 1, 0.25, 67);
                Knock(s, 0.07, 420, 1, 0.9, 0.25, 79);
                Ring(s, 0.07, 155, 0.6, 32, 700);   // the lid shuts
                return Finish(s, 0.95);
            }
        }
    }

    /// <summary>A knock: the uneven overtones of a wooden bar, gone in a few hundredths of a second, and the stick's click.</summary>
    private static void Knock(float[] s, double at, double freq, double level, double damp, double click, uint seed)
    {
        Ring(s, at, freq, level * 0.80, 62 * damp, 2600);
        Ring(s, at, freq * 2.57, level * 0.42, 95 * damp, 2600);
        Ring(s, at, freq * 4.93, level * 0.18, 150 * damp, 2600);
        double low = 0;
        for (int i = (int)(at * Rate), n = 0; i < s.Length && n < Rate / 100; i++, n++)
        {
            seed = seed * 1664525u + 1013904223u;
            double white = seed / 2147483648.0 - 1;
            low += (white - low) * 0.45;   // takes the hiss off it
            s[i] += (float)(low * click * level * Math.Exp(-n * 900.0 / Rate));
        }
    }

    // ------------------------------------------------------------------ parts

    private static double Sine(double turns) => Math.Sin(turns * 2 * Math.PI);

    private static float[] Silence(double seconds) => new float[(int)Math.Ceiling(Rate * seconds)];

    /// <summary>Adds a tone that starts at once (<paramref name="attack"/> per second) and dies away (<paramref name="decay"/> per second).</summary>
    private static void Ring(float[] s, double at, double freq, double level, double decay, double attack)
    {
        int start = (int)(at * Rate);
        for (int i = start; i < s.Length; i++)
        {
            double t = (i - start) / (double)Rate;
            s[i] += (float)(Sine(freq * t) * level * Math.Min(1, t * attack) * Math.Exp(-t * decay));
        }
    }

    /// <summary>Scales the loudest sample to <paramref name="peak"/> and fades out what is still ringing at the end.</summary>
    private static float[] Finish(float[] s, double peak)
    {
        float max = 1e-6f;
        for (int i = 0; i < s.Length; i++)
            max = Math.Max(max, Math.Abs(s[i]));
        int fade = Math.Min(s.Length, Rate / 125);
        for (int i = 0; i < s.Length; i++)
        {
            int left = s.Length - 1 - i;
            s[i] *= (float)(peak / max * (left < fade ? left / (double)fade : 1));
        }
        return s;
    }
}
