using System.Collections.Generic;

namespace Twisty.UI;

/// <summary>
/// What each page of someone else's menu looks like from outside: its panels and buttons where the real pages have them, with
/// the labels that never change. Anything that says something (names, numbers, flags, the room, which settings are on) isn't
/// known here, as it isn't sent (<see cref="Network.ShareState"/>): in its place there are plain bars. Pure layout with no
/// engine calls, so it can be drawn outside the game.
/// </summary>
internal static class MenuSketch
{
    internal enum Kind { Panel, Button, Bar, Dot, Label }

    /// <summary>One thing on a page, in the page's space (metres). A button's label is centred on it.</summary>
    internal readonly struct Part
    {
        public readonly Kind Kind;
        public readonly GlassTone Tone;
        public readonly float X, Y, W, H, Font;
        public readonly string Text;
        /// <summary>Lies on a button rather than on the menu, so it stands out with it (Wood) and takes its ink.</summary>
        public readonly bool OnButton;

        public Part(Kind kind, GlassTone tone, float x, float y, float w, float h, float font = 0f, string text = "", bool onButton = false)
        {
            Kind = kind;
            Tone = tone;
            X = x;
            Y = y;
            W = w;
            H = h;
            Font = font;
            Text = text;
            OnButton = onButton;
        }
    }

    /// <summary>In <see cref="TabletController.Page"/> order.</summary>
    internal static readonly string[] Titles = { "PLAYERS", "INSPECT", "LOBBY", "WORLD", "SETTINGS", "THEME" };

    private static readonly string[] s_inspectTabs = { "PLAYER", "LIVE", "ME" };
    private static readonly string[] s_queues = { "DEFAULT", "MINIGAMES", "COMPETITIVE" };
    private static readonly string[] s_styles = { "TWISTY", "SAKURAA", "WOOD" };
    private static readonly string[] s_toggles =
    {
        "NAMETAGS", "SHOW FPS", "SHOW PLATFORM", "SHOW FLAGS", "SHOW HZ", "MOD-PROPS FLAG", "ADB FLAG", "HAPTICS",
        "UI SOUNDS", "FOLLOW VIEW", "STICK CURSOR", "SHARING",
    };

    private const float L = TabletLayout.Left, R = TabletLayout.Right, G = TabletLayout.Gap, Inner = TabletLayout.InnerWidth;
    private const float Top = TabletLayout.ContentTop, Bottom = TabletLayout.ContentBottom;
    private const float BarH = 0.0032f;

    /// <summary>Fills <paramref name="to"/> with a page's parts. <paramref name="rows"/> is how many players PLAYERS lists.</summary>
    internal static void Fill(int page, int style, int rows, List<Part> to)
    {
        to.Clear();
        switch (page)
        {
            case 0: Players(to, rows); break;
            case 1: Inspect(to); break;
            case 2: Lobby(to); break;
            case 3: World(to); break;
            case 4: Settings(to); break;
            default: Theme(to, style); break;
        }
    }

    private static void Button(List<Part> to, string text, float x, float y, float w, float h, float font, GlassTone tone = GlassTone.Raised) =>
        to.Add(new Part(Kind.Button, tone, x, y, w, h, font, text));

    private static void Panel(List<Part> to, GlassTone tone, float x, float y, float w, float h) => to.Add(new Part(Kind.Panel, tone, x, y, w, h));

    /// <summary>Stands for a line of text starting at <paramref name="left"/>.</summary>
    private static void Bar(List<Part> to, float left, float y, float w, bool onButton = false) =>
        to.Add(new Part(Kind.Bar, GlassTone.Raised, left + w * 0.5f, y, w, BarH, onButton: onButton));

    private static void Dot(List<Part> to, float x, float y, float d, bool onButton = false) =>
        to.Add(new Part(Kind.Dot, GlassTone.Raised, x, y, d, d, onButton: onButton));

    /// <summary>A caption starting at <paramref name="left"/>.</summary>
    private static void Label(List<Part> to, string text, float left, float y, float w, float font = 0.5f) =>
        to.Add(new Part(Kind.Label, GlassTone.Base, left + w * 0.5f, y, w, 0.010f, font, text));

    /// <summary>A dark box with a bar in it.</summary>
    private static void Value(List<Part> to, float x, float y, float w, float h)
    {
        Panel(to, GlassTone.Dark, x, y, w, h);
        Bar(to, x - w * 0.22f, y, w * 0.44f);
    }

    private static void Players(List<Part> to, int rows)
    {
        const float colGap = 0.006f, colW = (Inner - colGap) * 0.5f, rowH = (TabletLayout.ContentHeight - G * 4f) / 5f;
        for (int i = 0; i < rows && i < 10; i++)
        {
            float cx = L + colW * 0.5f + i / 5 * (colW + colGap), cy = Top - rowH * 0.5f - i % 5 * (rowH + G);
            Button(to, "", cx, cy, colW, rowH, 0f);
            float left = cx - colW * 0.5f;
            Dot(to, left + 0.0105f, cy, 0.009f, onButton: true);
            Bar(to, left + 0.020f, cy + rowH * 0.17f, 0.034f + 0.007f * (i * 5 % 4), onButton: true);
            Bar(to, left + 0.020f, cy - rowH * 0.24f, 0.022f, onButton: true);
            Bar(to, left + colW - 0.030f, cy, 0.014f, onButton: true);
        }
    }

    private static void Inspect(List<Part> to)
    {
        const float tabH = 0.012f, tabW = (Inner - G * 2f) / 3f, tabY = Top - tabH * 0.5f;
        for (int i = 0; i < 3; i++)
            Button(to, s_inspectTabs[i], L + tabW * 0.5f + i * (tabW + G), tabY, tabW, tabH, 0.5f, i == 0 ? GlassTone.Accent : GlassTone.Raised);

        const float nameH = 0.016f, nameY = Top - tabH - G - nameH * 0.5f, btnW = 0.040f, btnH = 0.015f;
        Dot(to, L + 0.007f, nameY, 0.012f);
        Bar(to, L + 0.017f, nameY, 0.060f);
        const float clearX = R - btnW * 0.5f;
        Button(to, "MUTE", clearX - 2f * (btnW + G), nameY, btnW, btnH, 0.6f);
        Button(to, "REPORT", clearX - btnW - G, nameY, btnW, btnH, 0.6f);
        Button(to, "CLEAR", clearX, nameY, btnW, btnH, 0.6f);

        const float cellH = 0.024f, cellY = nameY - nameH * 0.5f - G - cellH * 0.5f, platW = 0.090f, statW = (Inner - platW - G * 4f) / 4f;
        float x = L;
        for (int i = 0; i < 5; i++)
        {
            float w = i == 0 ? platW : statW;
            Panel(to, GlassTone.Cell, x + w * 0.5f, cellY, w, cellH);
            Bar(to, x + w * 0.5f - w * 0.22f, cellY - 0.003f, w * 0.44f);
            x += w + G;
        }
        const float sourceY = cellY - cellH * 0.5f - 0.006f, tweakY = sourceY - 0.0095f;
        Bar(to, L, sourceY, 0.090f);
        Label(to, "ADB", L, tweakY, 0.021f);
        Bar(to, L + 0.021f, tweakY, 0.070f);
        Label(to, "PREDS", R - 0.066f, tweakY, 0.030f);
        Bar(to, R - 0.026f, tweakY, 0.026f);
        for (int i = 0; i < 3; i++)
        {
            float y = tweakY - 0.013f - i * 0.0105f;
            Dot(to, L + 0.0035f, y, 0.005f);
            Bar(to, L + 0.009f, y, 0.046f);
            Bar(to, L + 0.078f, y, 0.090f + 0.022f * (i * 3 % 4));
        }
    }

    private static void Lobby(List<Part> to)
    {
        const float g = 0.002f, capW = 0.040f, rowH = 0.019f, gridH = 0.017f, stripH = 0.017f, groupGap = 0.003f, left = L + capW, w = R - left;
        float y = Top - 0.0005f - rowH * 0.5f;
        Label(to, "QUEUE", L, y, 0.038f);
        const float queueW = (w - 2f * g) / 3f;
        for (int i = 0; i < 3; i++)
            Button(to, s_queues[i], left + queueW * 0.5f + i * (queueW + g), y, queueW, rowH, 0.5f);

        y -= rowH * 0.5f + groupGap + gridH * 0.5f;
        Label(to, "MODE", L, y, 0.038f);
        const float modeW = (w - 3f * g) / 4f;
        for (int i = 0; i < 8; i++)
        {
            float cx = left + modeW * 0.5f + i % 4 * (modeW + g), cy = y - i / 4 * (gridH + g);
            Button(to, "", cx, cy, modeW, gridH, 0f);
            Bar(to, cx - modeW * 0.28f, cy, modeW * 0.56f, onButton: true);
        }

        y -= 2f * (gridH + g) + gridH * 0.5f + groupGap + rowH * 0.5f;
        Label(to, "ROOM", L, y, 0.038f);
        const float valueW = 0.080f, segW = (w - valueW - 2f * g) * 0.5f;
        Button(to, "HOP", left + segW * 0.5f, y, segW, rowH, 0.65f);
        Button(to, "DISCONNECT", left + segW * 1.5f + g, y, segW, rowH, 0.5f);
        Value(to, R - valueW * 0.5f, y, valueW, rowH);
        y -= rowH * 0.5f + groupGap + stripH * 0.5f;
        Panel(to, GlassTone.Dark, 0f, y, Inner, stripH);
        Label(to, "NOW", L + 0.008f, y, 0.028f);
        Bar(to, L + 0.038f, y, 0.070f);
    }

    private static void World(List<Part> to)
    {
        const float rowH = 0.019f, rowStep = rowH + 0.005f, capW = 0.040f, toggleW = 0.090f, arrowW = 0.026f, segGap = 0.002f;
        const float left = L + capW, right = R - toggleW - 0.008f, toggleX = R - toggleW * 0.5f, segW = (right - left - segGap) * 0.5f;
        float y = Top - 0.002f - rowH * 0.5f;
        Label(to, "TIME", L, y, 0.038f);
        Button(to, "<", left + arrowW * 0.5f, y, arrowW, rowH, 0.9f);
        Value(to, (left + right) * 0.5f, y, right - left - 2f * (arrowW + G), rowH);
        Button(to, ">", right - arrowW * 0.5f, y, arrowW, rowH, 0.9f);
        Button(to, "FORCE TIME", toggleX, y, toggleW, rowH, 0.6f);
        y -= rowStep;
        Label(to, "WEATHER", L, y, 0.038f);
        Button(to, "CLEAR", left + segW * 0.5f, y, segW, rowH, 0.65f);
        Button(to, "RAIN", right - segW * 0.5f, y, segW, rowH, 0.65f);
        Button(to, "FORCE WEATHER", toggleX, y, toggleW, rowH, 0.6f);
        y -= rowStep;
        const float playW = 0.050f, playX = left + arrowW + G + playW * 0.5f, nextX = playX + playW * 0.5f + G + arrowW * 0.5f;
        const float lineLeft = nextX + arrowW * 0.5f + G;
        Label(to, "MEDIA", L, y, 0.038f);
        Button(to, "<<", left + arrowW * 0.5f, y, arrowW, rowH, 0.7f);
        Button(to, "PLAY", playX, y, playW, rowH, 0.55f);
        Button(to, ">>", nextX, y, arrowW, rowH, 0.7f);
        Value(to, (lineLeft + R) * 0.5f, y, R - lineLeft, rowH);
        y -= rowStep;
        Label(to, "CAMERA", L, y, 0.038f);
        Button(to, "TAKE OUT", (left + right) * 0.5f, y, right - left, rowH, 0.65f);
        Value(to, toggleX, y, toggleW, rowH);
        y -= rowStep;
        Panel(to, GlassTone.Dark, (L + right) * 0.5f, y, right - L, rowH);
        Label(to, "NOW", L + 0.006f, y, 0.020f);
        Bar(to, L + 0.028f, y, 0.040f);
        Button(to, "BOTS", toggleX, y, toggleW, rowH, 0.6f);
    }

    private static void Settings(List<Part> to)
    {
        const float btnH = 0.022f, toggleH = 0.0165f, toggleGap = 0.003f, btnW = (Inner - G * 3f) / 4f, top = Top - toggleH * 0.5f;
        for (int i = 0; i < s_toggles.Length; i++)
            Button(to, s_toggles[i], L + btnW * 0.5f + i % 4 * (btnW + G), top - i / 4 * (toggleH + toggleGap), btnW, toggleH, 0.42f);

        const float capY = top - 2f * (toggleH + toggleGap) - toggleH * 0.5f - 0.0115f, stepY = capY - 0.005f - btnH * 0.5f - 0.002f;
        const float halfW = (Inner - 0.010f) * 0.5f, recY = Bottom + btnH * 0.5f + 0.002f;
        Stepper(to, "LOW-FPS THRESHOLD", L, capY, stepY, halfW, btnH);
        Stepper(to, "MENU SIZE", L + halfW + 0.010f, capY, stepY, halfW, btnH);
        Stepper(to, "", L, capY, recY, halfW, btnH);
        Button(to, "REC", L + halfW + 0.010f + halfW * 0.5f, recY, halfW, btnH, 0.65f);
    }

    private static void Theme(List<Part> to, int style)
    {
        // The carousel, stood still: the theme in use in the middle, the other two beside it.
        const float cardY = Top - ThemeCarousel.CardH * 0.5f;
        for (int i = -1; i <= 1; i++)
        {
            float k = i == 0 ? 1f : 0.76f;
            Button(to, s_styles[(style + i + 3) % 3], i * 0.083f, cardY, ThemeCarousel.CardW * k, ThemeCarousel.CardH * k, 0.7f * k,
                i == 0 ? GlassTone.Accent : GlassTone.Dark);
        }
        Button(to, "<", L + 0.009f, cardY, 0.018f, 0.030f, 0.9f);
        Button(to, ">", R - 0.009f, cardY, 0.018f, 0.030f, 0.9f);

        const float capY = Top - ThemeCarousel.Height, swatchH = 0.0135f, swatchW = (Inner - G * 11f) / 12f, swatchY = capY - 0.0055f - swatchH * 0.5f;
        Label(to, "ACCENT COLOUR", L, capY, 0.10f);
        for (int i = 0; i < 12; i++)
            Panel(to, GlassTone.Cell, L + swatchW * 0.5f + i * (swatchW + G), swatchY, swatchW, swatchH);
        const float btnH = 0.015f, halfW = (Inner - 0.010f) * 0.5f, stepCapY = swatchY - swatchH * 0.5f - 0.0065f, stepY = stepCapY - 0.0055f - btnH * 0.5f;
        Stepper(to, "FINE HUE", L, stepCapY, stepY, halfW, btnH);
        Stepper(to, "TEXT WEIGHT", L + halfW + 0.010f, stepCapY, stepY, halfW, btnH);

        const float footH = 0.014f, menuCapW = 0.030f, pickW = 0.058f, resetW = 0.056f, footY = Bottom + footH * 0.5f, pickX = L + menuCapW + pickW * 0.5f;
        Label(to, "MENU", L, footY, menuCapW);
        Button(to, "FLOATING", pickX, footY, pickW, footH, 0.5f);
        Button(to, "HANDHELD", pickX + pickW + G, footY, pickW, footH, 0.5f);
        Button(to, "HAND LOCK", pickX + 2f * (pickW + G), footY, pickW, footH, 0.5f);
        Button(to, "RESET", R - resetW * 0.5f, footY, resetW, footH, 0.55f);
    }

    private static void Stepper(List<Part> to, string caption, float left, float capY, float y, float w, float h)
    {
        const float btnW = 0.026f;
        if (caption.Length > 0)
            Label(to, caption, left, capY, w);
        Button(to, "-", left + btnW * 0.5f, y, btnW, h, 0.9f);
        Button(to, "+", left + w - btnW * 0.5f, y, btnW, h, 0.9f);
        Value(to, left + w * 0.5f, y, w - 2f * (btnW + G), h);
    }
}
