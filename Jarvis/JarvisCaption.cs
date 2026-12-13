using System.Collections.Generic;
using TMPro;
using Twisty.Input;
using Twisty.UI;
using UnityEngine;

namespace Twisty.Jarvis;

/// <summary>
/// A small glass caption that floats low in front of the player's view while Jarvis listens, thinks and speaks.
/// It is a local object, so only this player sees it. Built on first use; costs nothing while hidden.
/// </summary>
internal sealed class JarvisCaption
{
    internal enum Tone { Normal, Dim, Warn, Listening }

    private const float Distance = 0.65f;
    private const float Drop = 0.2f;
    private const float Width = 0.30f;
    private const float Pad = 0.010f;
    private const float Font = 0.9f;
    private const float FollowSpeed = 10f;

    private GameObject? _root;
    private GameObject? _panel;
    private TextMeshPro? _text;
    private float _hideAt = float.MaxValue;
    private bool _placed;
    private bool _hidden;
    private bool _cameraHidden;
    private readonly List<Renderer> _renderers = new(4);

    /// <summary>The built caption, for <see cref="HideFromCamera"/>.</summary>
    private static JarvisCaption? s_live;

    /// <summary>Shows <paramref name="text"/>; it stays until replaced, or for <paramref name="holdSeconds"/> when above 0.</summary>
    public void Show(string text, Tone tone, float holdSeconds)
    {
        if (!Ensure())
            return;
        _text!.SetText(text);
        _text.color = tone switch
        {
            Tone.Dim => GlassTheme.TextDim,
            Tone.Warn => GlassTheme.Warn,
            _ => GlassTheme.Text,
        };
        UIKit.SetPanelTone(_panel!, tone == Tone.Listening ? GlassTone.Accent : tone == Tone.Warn ? GlassTone.Dark : GlassTone.Base);

        float s = UIKit.TextScale;
        float textW = Width - 2f * Pad;
        float textH = Mathf.Clamp(_text.GetPreferredValues(text, textW / s, 0f).y * s, 0.012f, 0.16f);
        UIKit.SetPanelSize(_panel!, new Vector2(Width, textH + 2f * Pad));
        UIKit.SetLabelRect(_text, new Vector2(textW, textH));

        _hideAt = holdSeconds > 0f ? Time.unscaledTime + holdSeconds : float.MaxValue;
        if (!_root!.activeSelf)
        {
            _root.SetActive(true);
            _placed = false;
        }
        Follow();
        ApplyHidden();
    }

    /// <summary>Keeps the caption out of Jarvis's own picture for the one frame it is taken.</summary>
    public void SetHidden(bool hidden)
    {
        _hidden = hidden;
        ApplyHidden();
    }

    /// <summary>
    /// Keeps the caption out of the hand camera's picture while it draws (outside 1ST it hangs between you and the
    /// lens); false puts it back. Cheap, and safe before the caption exists.
    /// </summary>
    internal static void HideFromCamera(bool hidden)
    {
        JarvisCaption? caption = s_live;
        if (caption == null || caption._cameraHidden == hidden)
            return;
        caption._cameraHidden = hidden;
        caption.ApplyHidden();
    }

    private void ApplyHidden()
    {
        if (_root == null)
            return;
        _root.GetComponentsInChildren(true, _renderers);
        bool off = _hidden || _cameraHidden;
        for (int i = 0; i < _renderers.Count; i++)
            _renderers[i].forceRenderingOff = off;
    }

    public void HideAfter(float seconds) => _hideAt = Mathf.Min(_hideAt, Time.unscaledTime + seconds);

    /// <summary>Keeps the caption in front of the head (smoothed), and hides it when its time is up.</summary>
    public void Follow()
    {
        if (_root == null || !_root.activeSelf)
            return;
        if (Time.unscaledTime >= _hideAt)
        {
            _root.SetActive(false);
            return;
        }
        Transform? head = HandInput.Head;
        if (head == null)
            return;

        float scale = HandInput.PlayerScale;
        Vector3 target = head.position + head.forward * (Distance * scale) - head.up * (Drop * scale);
        Transform t = _root.transform;
        Vector3 pos = _placed ? Vector3.Lerp(t.position, target, 1f - Mathf.Exp(-FollowSpeed * Time.unscaledDeltaTime)) : target;
        _placed = true;
        // Faces look toward local -Z, so +Z points away from the viewer.
        t.SetPositionAndRotation(pos, Quaternion.LookRotation(pos - head.position, head.up));
        t.localScale = new Vector3(scale, scale, scale);
    }

    public void Destroy()
    {
        if (_root != null)
            Object.Destroy(_root);
        _root = null;
        if (s_live == this)
            s_live = null;
    }

    private bool Ensure()
    {
        if (_root != null)
            return true;
        if (!GlassTheme.TryInit())
            return false;

        _root = new GameObject("TwistyJarvisCaption");
        Object.DontDestroyOnLoad(_root);
        _panel = UIKit.Panel(_root.transform, "Panel", Vector3.zero, new Vector2(Width, 0.03f), GlassTone.Base, 0.012f);
        _text = UIKit.Label(_panel.transform, "Text", Vector3.zero, new Vector2(Width - 2f * Pad, 0.012f), Font,
            TextAlignmentOptions.Center, GlassTheme.Text);
        _text.textWrappingMode = TextWrappingModes.Normal;
        _text.overflowMode = TextOverflowModes.Overflow;
        _text.richText = false;
        _root.SetActive(false);
        s_live = this;
        return true;
    }
}
