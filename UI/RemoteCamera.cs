using TMPro;
using Twisty.HandCam;
using Twisty.Network;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Another Twisty user's hand camera, in their theme and laid out like the real one (<see cref="HandCamera"/>). Its screen
/// stays dark, as the picture is only on their PC, but the mode is lit, and it glows red and shows a red light while they
/// film, so you can tell.
/// </summary>
internal sealed class RemoteCamera : RemoteThing
{
    private static readonly Color s_dark = new(0.03f, 0.03f, 0.05f, 1f), s_ring = new(0.18f, 0.18f, 0.2f, 1f);

    private readonly MeshRenderer[] _modes = new MeshRenderer[ShareState.CameraModes];
    private readonly TextMeshPro[] _modeLabels = new TextMeshPro[ShareState.CameraModes];
    private readonly GameObject _recDot;
    private int _mode = -1;

    internal RemoteCamera(RemoteLook look) : base("Twisty Remote Camera", look, new Vector2(HandCamera.BodyW, HandCamera.BodyH), 0.03f, 14f, 0.5f)
    {
        var size = new Vector2(HandCamera.BodyW, HandCamera.BodyH);
        const float z = TabletLayout.ZContent, G = TabletLayout.Gap;
        for (int side = 0; side < 2; side++)
        {
            float x = side == 0 ? -HandCamera.GripX : HandCamera.GripX;
            look.Panel(BodyT, "GripWell", GlassTone.Dark, new Vector3(x, 0f, -0.001f), new Vector2(HandCamera.GripW + 0.006f, HandCamera.GripH + 0.006f),
                (HandCamera.GripW + 0.006f) * 0.5f, RemoteLook.On);
            Transform grip = look.Panel(BodyT, "Grip", GlassTone.Cell, new Vector3(x, 0f, -0.0025f), new Vector2(HandCamera.GripW, HandCamera.GripH),
                HandCamera.GripW * 0.5f, RemoteLook.OnTop).transform;
            for (int i = 0; i < 4; i++)
            {
                MeshRenderer ridge = look.Mark(grip, "Ridge", GlassTheme.Quad, new Color(0f, 0f, 0f, 0.35f));
                ridge.transform.localPosition = new Vector3(0f, (i - 1.5f) * 0.012f, -0.0008f);
                ridge.transform.localScale = new Vector3(HandCamera.GripW * 0.42f, 0.0026f, 1f);
            }
        }

        // The screen, switched off as far as anyone else can see.
        const float ScreenH = HandCamera.ScreenH;
        look.Panel(BodyT, "Frame", GlassTone.Dark, new Vector3(0f, HandCamera.ScreenCy, z), new Vector2(HandCamera.FrameW, ScreenH + 2f * HandCamera.FrameBorder),
            0.006f, RemoteLook.On);
        MeshRenderer screen = look.Mark(BodyT, "Screen", GlassTheme.Quad, s_dark);
        screen.transform.localPosition = new Vector3(0f, HandCamera.ScreenCy, z - 0.0006f);
        screen.transform.localScale = new Vector3(HandCamera.ScreenW, ScreenH, 1f);
        look.Dot(BodyT, "FrontLens", new Vector3(0f, HandCamera.FrontLensY, z - UIKit.DotLift), 0.004f, s_dark);
        _recDot = look.Dot(BodyT, "RecDot", new Vector3(HandCamera.ScreenW * 0.5f - 0.008f, HandCamera.ScreenCy + ScreenH * 0.5f - 0.008f, z - 0.0018f), 0.008f,
            GlassTheme.Bad, RemoteLook.MarksOver).gameObject;
        _recDot.SetActive(false);

        const float modeW = (HandCamera.FrameW - 3f * G) / 4f;
        for (int i = 0; i < _modes.Length; i++)
        {
            Transform mode = look.Button(Details, HandCamera.ModeLabels[i], -HandCamera.FrameW * 0.5f + modeW * 0.5f + i * (modeW + G), HandCamera.ModeY, modeW, HandCamera.ModeH, 0.45f);
            _modes[i] = mode.GetComponent<MeshRenderer>();
            _modeLabels[i] = mode.GetComponentInChildren<TextMeshPro>();
        }

        // Left column: SMOOTH, FOV, FLIP, MIC, MUTE. Right column: X, REC, PHOTO.
        const float stepperH = 0.0255f, buttonH = 0.018f, colX = HandCamera.LeftColX, colW = HandCamera.ColW;
        const float gap = (HandCamera.CH - 2f * stepperH - 3f * buttonH) / 4f;
        float y = HandCamera.Top;
        Stepper("SMOOTH", y);
        y -= stepperH + gap;
        Stepper("FOV", y);
        y -= stepperH + gap;
        look.Button(Details, "FLIP", colX, y - buttonH * 0.5f, colW, buttonH, 0.5f);
        y -= buttonH + gap;
        look.Button(Details, "MIC", colX, y - buttonH * 0.5f, colW, buttonH, 0.5f);
        y -= buttonH + gap;
        look.Button(Details, "MUTE", colX, y - buttonH * 0.5f, colW, buttonH, 0.5f, GlassTone.Danger);

        const float closeS = 0.016f, btnTop = HandCamera.Top - closeS - G, btnH = (btnTop - HandCamera.Bottom - G) * 0.5f;
        look.Button(Details, "X", HandCamera.CW * 0.5f - closeS * 0.5f, HandCamera.Top - closeS * 0.5f, closeS, closeS, 0.55f);
        look.Button(Details, "REC", HandCamera.RightColX, btnTop - btnH * 0.5f, colW, btnH, 0.6f, GlassTone.Danger);
        look.Button(Details, "PHOTO", HandCamera.RightColX, HandCamera.Bottom + btnH * 0.5f, colW, btnH, 0.6f, GlassTone.Accent);

        // The back, with the lens behind the screen.
        Transform back = look.BackOf(BodyT, size, 0.03f);
        look.Dot(back, "LensRing", new Vector3(0f, HandCamera.ScreenCy, -0.001f), 0.04f, s_ring, RemoteLook.OnBack);
        look.Dot(back, "Lens", new Vector3(0f, HandCamera.ScreenCy, -0.002f), 0.026f, s_dark, RemoteLook.OverBack);
        Built();

        void Stepper(string caption, float top)
        {
            const float captionH = 0.008f, rowH = 0.016f, stepW = 0.013f;
            look.Tinted(look.Label(Details, caption, colX, top - captionH * 0.5f, colW, 0.26f, TextAlignmentOptions.Center, GlassTheme.Text), title: false);
            float row = top - captionH - 0.0015f - rowH * 0.5f;
            look.Button(Details, "-", colX - colW * 0.5f + stepW * 0.5f, row, stepW, rowH, 0.7f);
            look.Button(Details, "+", colX + colW * 0.5f - stepW * 0.5f, row, stepW, rowH, 0.7f);
        }
    }

    /// <summary>Per frame, after <see cref="RemoteThing.Place"/>.</summary>
    internal void Show(int mode, bool recording)
    {
        Glow(0.34f, recording ? GlassTheme.Bad : null);
        // Blinks, like the light on a real one.
        bool lit = recording && Mathf.Repeat(Time.unscaledTime, 1f) < 0.65f;
        if (_recDot.activeSelf != lit)
            _recDot.SetActive(lit);
        if (mode == _mode)
            return;
        _mode = mode;
        for (int i = 0; i < _modes.Length; i++)
        {
            GlassTone tone = (int)HandCamera.ModeRow[i] == mode ? GlassTone.Accent : GlassTone.Raised;
            _modes[i].sharedMaterial = Look.PanelMaterial(tone, RemoteLook.On);
            _modeLabels[i].color = GlassTheme.ButtonInk(Look.Theme, tone, 1, false);
        }
    }
}
