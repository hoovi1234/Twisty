using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using GorillaNetworking;
using Twisty.Ai;
using Twisty.Config;
using Twisty.Network;
using Twisty.Players;
using Twisty.Recording;
using UnityEngine;

namespace Twisty.UI;

/// <summary>
/// Desktop (monitor) window, drawn with IMGUI and toggled with <see cref="Settings.DesktopToggleKey"/> (F2):
/// join a room by code or disconnect, browse players with their full flag reasons, ask the AI, configure the AI
/// endpoint, and control recording. Keys are read from IMGUI events, which works with either Unity input backend.
/// </summary>
public sealed class DesktopMenu : MonoBehaviour
{
    private enum Tab { Lobby, Players, Ai, Jarvis, Record, Shield }
    private static readonly string[] TabNames = { "Lobby", "Players", "AI", "Jarvis", "Record", "Shield" };
    private static readonly string[] ButtonNames = { "None", "X", "A", "L stick", "R stick" };
    private static readonly string[] HudCorners = { "Top left", "Top right", "Bottom left", "Bottom right" };
    private static readonly string[] HudLevels = { "Likely cheaters", "Suspicious too" };
    private static readonly string[] CameraModes = { "SELFIE", "1ST", "3RD" };
    private static readonly string[] CameraUiModes = { "Never", "SELFIE and LOCK", "Every mode" };
    private static readonly string[] AiProviders = { "Your API endpoint", "Claude Code" };

    private const int WindowId = 0x7457;   // "tW"
    private const int MirrorWindowId = 0x7458;
    private const float BaseHeight = 1080f;
    private const float MirrorImageWidth = 700f;

    private bool _open;
    private bool _mirrorOpen;
    private Rect _mirrorRect = new(620, 40, 724, 560);
    private Tab _tab;
    private Rect _rect = new(40, 40, 560, 600);
    private Vector2 _scroll;
    private Vector2 _answerScroll;
    private string _roomCode = "";
    private const int PickSuper = 1000;
    private int _pickQueue = -1;   // a queue pressed in the Lobby tab, applied at the next layout pass
    private int _pickMode = -1;    // a game mode (or PickSuper) pressed there, likewise
    private string _question = "";
    private string _lobbyQuestion = "";
    private string _aiUrl = "", _aiKey = "", _aiModel = "", _claudePath = "", _ffmpeg = "", _folder = "";
    private string _jVoice = "", _jTts = "", _jStt = "", _jUrl = "", _jKey = "", _jAsk = "", _jSay = "";
    private string _sProvider = "", _sKey = "", _sUrl = "", _jSpeech = "", _jNvVoice = "", _jVision = "";
    private bool _fieldsLoaded;
    private string? _selectedKey;
    private bool _prevCursorVisible;
    private CursorLockMode _prevCursorLock;

    private GUIStyle? _wrap;
    private GUIStyle? _bold;

    private void OnGUI()
    {
        try
        {
            Event e = Event.current;
            KeyCode toggle = Settings.DesktopToggleKey != null ? Settings.DesktopToggleKey.Value : KeyCode.F2;
            KeyCode mirrorKey = Settings.MirrorToggleKey != null ? Settings.MirrorToggleKey.Value : KeyCode.F3;
            if (e.type == EventType.KeyDown && e.keyCode == toggle)
            {
                SetOpen(!_open, _mirrorOpen);
                e.Use();
            }
            else if (e.type == EventType.KeyDown && e.keyCode == mirrorKey)
            {
                SetOpen(_open, !_mirrorOpen);
                e.Use();
            }
            if (!_open && !_mirrorOpen)
                return;

            EnsureStyles();

            // Scale with the window height so the menu stays readable on large monitors.
            float scale = Mathf.Max(1f, Screen.height / BaseHeight);
            Matrix4x4 old = GUI.matrix;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            if (_open)
            {
                LoadFields();
                _rect = GUILayout.Window(WindowId, _rect, DrawWindow, "Twisty " + Constants.Version + "   (" + toggle + " to hide)");
            }
            if (_mirrorOpen)
                _mirrorRect = GUILayout.Window(MirrorWindowId, _mirrorRect, DrawMirror, "Menu   (" + mirrorKey + " to hide)");
            GUI.matrix = old;
        }
        catch (Exception ex)
        {
            Log.Once("DesktopMenu.OnGUI", ex);
        }
    }

    private void SetOpen(bool open, bool mirror)
    {
        bool wasAny = _open || _mirrorOpen;
        if (open && !_open)
            _fieldsLoaded = false;
        _open = open;
        _mirrorOpen = mirror;
        TabletController.MirrorWanted = mirror;
        if (!mirror)
            TabletController.Instance?.MirrorPointer(null, false);

        bool any = open || mirror;
        if (any == wasAny)
            return;
        if (any)
        {
            _prevCursorVisible = Cursor.visible;
            _prevCursorLock = Cursor.lockState;
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }
        else
        {
            Cursor.visible = _prevCursorVisible;
            Cursor.lockState = _prevCursorLock;
        }
    }

    private void EnsureStyles()
    {
        if (_wrap != null)
            return;
        _wrap = new GUIStyle(GUI.skin.label) { wordWrap = true, richText = false };
        _bold = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, richText = false };
    }

    private void LoadFields()
    {
        if (_fieldsLoaded)
            return;
        _fieldsLoaded = true;
        _aiUrl = Settings.AiUrl.Value;
        _aiKey = Settings.AiApiKey.Value;
        _aiModel = Settings.AiModel.Value;
        _claudePath = Settings.ClaudePath.Value;
        _ffmpeg = Settings.FfmpegPath.Value;
        _folder = Settings.RecordingFolder.Value;
        _jVoice = Settings.JarvisVoice.Value;
        _jTts = Settings.JarvisTtsModel.Value;
        _jStt = Settings.JarvisSttModel.Value;
        _jUrl = Settings.JarvisUrl.Value;
        _jKey = Settings.JarvisApiKey.Value;
        _sProvider = Settings.JarvisSearchProvider.Value;
        _jSpeech = Settings.JarvisSpeechProvider.Value;
        _jNvVoice = Settings.JarvisNvidiaVoice.Value;
        _jVision = Settings.JarvisVisionModel.Value;
        _sKey = Settings.JarvisSearchKey.Value;
        _sUrl = Settings.JarvisSearchUrl.Value;
    }

    private void OnDisable() => TabletController.MirrorWanted = false;

    private void DrawWindow(int id)
    {
        GUILayout.BeginHorizontal();
        _tab = (Tab)GUILayout.Toolbar((int)_tab, TabNames);
        if (GUILayout.Toggle(_mirrorOpen, "Menu mirror", GUI.skin.button, GUILayout.Width(120)) != _mirrorOpen)
            SetOpen(_open, !_mirrorOpen);
        GUILayout.EndHorizontal();
        GUILayout.Space(6);
        switch (_tab)
        {
            case Tab.Lobby: DrawLobby(); break;
            case Tab.Players: DrawPlayers(); break;
            case Tab.Ai: DrawAi(); break;
            case Tab.Jarvis: DrawJarvis(); break;
            case Tab.Record: DrawRecord(); break;
            case Tab.Shield: DrawShield(); break;
        }
        GUI.DragWindow(new Rect(0, 0, 10000, 22));
    }

    // ------------------------------------------------------------------ tablet mirror

    /// <summary>
    /// The real tablet, rendered by its own camera, at the tablet's aspect ratio. The pointer is forwarded as
    /// image coordinates; clicks press the same buttons the fingertip does.
    /// </summary>
    private void DrawMirror(int id)
    {
        float h = MirrorImageWidth * TabletLayout.Height / TabletLayout.Width;
        Rect r = GUILayoutUtility.GetRect(MirrorImageWidth, h, GUILayout.Width(MirrorImageWidth), GUILayout.Height(h));
        TabletController? tablet = TabletController.Instance;
        RenderTexture? tex = tablet != null ? tablet.MirrorTexture : null;
        Event e = Event.current;

        if (tex == null)
        {
            if (e.type == EventType.Repaint)
                GUI.Box(r, "Starting the menu...");
        }
        else
        {
            if (e.type == EventType.Repaint)
                GUI.DrawTexture(r, tex, ScaleMode.StretchToFill, false);

            Vector2? uv = null;
            if (r.Contains(e.mousePosition))
                uv = new Vector2((e.mousePosition.x - r.x) / r.width, 1f - (e.mousePosition.y - r.y) / r.height);

            if (e.type == EventType.MouseDown && e.button == 0 && uv.HasValue)
            {
                tablet!.MirrorPointer(uv, true);
                e.Use();
            }
            else if (e.type == EventType.Repaint)
            {
                tablet!.MirrorPointer(uv, false);
            }
        }

        GUILayout.Label("Click the buttons like with the laser in VR. It also works while the menu is put away.", _wrap);
        GUI.DragWindow(new Rect(0, 0, 10000, 22));
    }

    // ------------------------------------------------------------------ lobby

    private void DrawLobby()
    {
        // Queue and mode presses change what this tab lists, so they are applied at the next layout pass, which keeps
        // IMGUI's layout and input passes over the same controls.
        if (Event.current.type == EventType.Layout)
            ApplyLobbyPicks();
        NetworkSystem? ns = NetworkSystem.Instance;
        bool inRoom = ns != null && ns.InRoom;
        string playing = Lobby.RoomMode;
        GUILayout.Label(inRoom
            ? "In room " + ns!.RoomName + "  -  " + ns.RoomPlayerCount + " players" + (playing.Length > 0 ? "  -  " + playing : "")
            : "Not in a room", _bold);

        GUILayout.Space(8);
        GUILayout.Label("Room code");
        GUILayout.BeginHorizontal();
        _roomCode = GUILayout.TextField(_roomCode, 12, GUILayout.Width(220)).ToUpperInvariant();
        if (GUILayout.Button("Join", GUILayout.Width(90)))
            Lobby.Join(_roomCode);
        GUI.enabled = !Lobby.Hopping;
        if (GUILayout.Button("Hop", GUILayout.Width(70)))
            Lobby.Hop();
        GUI.enabled = inRoom;
        if (GUILayout.Button("Disconnect", GUILayout.Width(110)))
            Lobby.Disconnect();
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Space(8);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Queue", GUILayout.Width(80));
        string queue = Lobby.Queue;
        for (int q = 0; q < Lobby.Queues.Length; q++)
        {
            bool on = string.Equals(queue, Lobby.Queues[q], StringComparison.OrdinalIgnoreCase);
            GUI.enabled = Lobby.CanPickQueue(q);
            if (GUILayout.Toggle(on, Lobby.Queues[q], GUI.skin.button, GUILayout.Width(110)) && !on)
                _pickQueue = q;
        }
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        Lobby.UpdateModes();
        int modes = Lobby.ModeCount;
        int cells = modes + (Lobby.HasSuper ? 1 : 0);
        for (int i = 0; i < cells; i++)
        {
            if (i % 4 == 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(i == 0 ? "Game mode" : "", GUILayout.Width(80));
            }
            bool super = i == modes;
            bool on = super ? Lobby.SuperOn : Lobby.ModePicked(i);
            if (GUILayout.Toggle(on, super ? "SUPER" : Lobby.ModeName(i), GUI.skin.button, GUILayout.Width(110)) != on && (super || !on))
                _pickMode = super ? PickSuper : i;
            if (i % 4 == 3 || i == cells - 1)
                GUILayout.EndHorizontal();
        }

        if (Lobby.Status.Length > 0)
            GUILayout.Label(Lobby.Status, _wrap);
        GUILayout.Space(8);
        GUILayout.Label("Joins through the game's own join-by-code (the same as typing the code on the computer). "
            + "Codes are letters and digits only. Hop leaves the room and joins a random public room for the same map, "
            + "like walking into the map's join trigger. The queue and game mode are set on the game's computer, as its "
            + "QUEUE screen and the map's mode buttons do, and apply when you next join: Hop to switch now. "
            + "Competitive opens once you beat the obstacle course in City.", _wrap);

        GUILayout.Space(8);
        Settings.ShareEnabled.Value = GUILayout.Toggle(Settings.ShareEnabled.Value,
            " Sharing: other Twisty users see my menu, hand camera and demo bots, and I see theirs");
        int peers = Share.Instance != null ? Share.Instance.Peers : 0;
        GUILayout.Label(!Settings.ShareEnabled.Value ? "Off: nothing is sent, and the room isn't told that you use Twisty."
            : !inRoom ? "The room is told that you use Twisty. Never what is on the menu or what the camera sees."
            : peers == 0 ? "No other Twisty users in this room (they need 1.9.2 or newer, with sharing on)."
            : peers == 1 ? "1 other Twisty user in this room."
            : peers + " other Twisty users in this room.", _wrap);
    }

    private void ApplyLobbyPicks()
    {
        if (_pickQueue >= 0)
            Lobby.SetQueue(_pickQueue);
        if (_pickMode == PickSuper)
            Lobby.ToggleSuper();
        else if (_pickMode >= 0 && _pickMode < Lobby.ModeCount)
            Lobby.PickMode(_pickMode);
        _pickQueue = -1;
        _pickMode = -1;
    }

    // ------------------------------------------------------------------ players

    private void DrawPlayers()
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        IReadOnlyList<PlayerInfo> players = tracker != null ? tracker.Shown : Array.Empty<PlayerInfo>();
        if (players.Count == 0)
        {
            GUILayout.Label("No other players.");
            return;
        }

        float t = Time.time;
        PlayerInfo? selected = null;
        _scroll = GUILayout.BeginScrollView(_scroll, GUILayout.Height(170));
        foreach (PlayerInfo p in players)
        {
            string key = AiClient.KeyFor(p);
            if (key == _selectedKey)
                selected = p;
            string line = string.Format(CultureInfo.InvariantCulture, "{0,-12}  {1,-10}  {2,3} fps  {3,5} m/s  {4}",
                p.DisplayName, p.Platform.Short, p.HasPacket ? p.Fps : 0, p.SpeedPeak.Get(t) >= 0f ? p.SpeedPeak.Get(t).ToString("0.0", CultureInfo.InvariantCulture) : "-",
                p.Level == Severity.Clean ? "clean" : TabletLayout.SeverityLabel(p.Level).ToLowerInvariant());
            if (GUILayout.Toggle(key == _selectedKey, line, GUI.skin.button))
                _selectedKey = key;
        }
        GUILayout.EndScrollView();

        if (selected == null)
        {
            GUILayout.Label("Pick a player.");
            return;
        }

        var inv = CultureInfo.InvariantCulture;
        GUILayout.Label(selected.DisplayName + (selected.IsMaster ? "  (master)" : ""), _bold);
        GUILayout.Label(string.Format(inv, "Platform {0} via {1}", selected.Platform.Short, selected.Platform.Source), _wrap);
        if (selected.HasPacket)
        {
            GUILayout.Label(string.Format(inv, "FPS {0} / avg {1} / min {2}   Ping {3} ms", selected.Fps, selected.AvgFps, selected.MinFps, selected.Ping));
            GUILayout.Label(string.Format(inv, "Speed {0:0.0} m/s (peak 10 s {1:0.0})   Reach {2:0.00} m (peak {3:0.00})",
                selected.SpeedNow, selected.SpeedPeak.Get(t), selected.ReachNow, selected.ReachPeak.Get(t)));
        }
        if (AccountAge.Get(selected.UserId, out DateTime created) == AccountAge.State.Ready)
            GUILayout.Label("Account created " + created.ToString("yyyy-MM-dd", inv));

        for (int i = 0; i < SuspicionInfo.All.Length; i++)
        {
            Suspicion flag = SuspicionInfo.All[i];
            if (selected.HasFlag(flag))
                GUILayout.Label("• " + SuspicionInfo.Label(flag) + ": " + selected.GetReason(flag), _wrap);
        }

        GUILayout.BeginHorizontal();
        bool muted = Moderation.IsMuted(selected);
        GUI.enabled = Moderation.CanModerate(selected);
        if (GUILayout.Button(muted ? "Unmute" : "Mute"))
            Moderation.SetMuted(selected, !muted);
        GUI.enabled = true;
        if (GUILayout.Button("Show on the menu") && tracker != null)
            tracker.Selected = selected;
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("Ask the AI about " + selected.DisplayName + " (optional question)");
        GUILayout.BeginHorizontal();
        _question = GUILayout.TextField(_question, 300);
        if (GUILayout.Button("Ask", GUILayout.Width(70)))
            AiClient.AskAboutPlayer(selected, _question);
        GUILayout.EndHorizontal();
        DrawAnswer(AiClient.Get(AiClient.KeyFor(selected)));
    }

    // ------------------------------------------------------------------ AI

    private void DrawAi()
    {
        GUILayout.Label("Who answers (Ask AI and Jarvis)", _bold);
        Settings.AiProvider.Value = GUILayout.Toolbar(Mathf.Clamp(Settings.AiProvider.Value, 0, 1), AiProviders);
        bool claude = Ai.ClaudeCode.Selected;
        if (claude)
        {
            GUILayout.Label("Uses Claude Code on this PC and its sign-in (your Claude plan), so there's no key to paste. "
                + "Install it from claude.com/claude-code and run claude once to sign in.", _wrap);
            GUILayout.Label("Model");
            string model = Ai.ClaudeCode.Model;
            int current = Array.IndexOf(Ai.ClaudeCode.Models, model.ToLowerInvariant());
            int picked = GUILayout.Toolbar(current, Ai.ClaudeCode.ModelLabels);
            if (picked != current && picked >= 0)
                Settings.ClaudeModel.Value = Ai.ClaudeCode.Models[picked];
            if (current < 0)
                GUILayout.Label("Using \"" + model + "\" from the config file.", _wrap);
            GUILayout.Label("Path to claude (empty = find it" + (Utilities.Wine.Detected ? "; a Linux path under Proton)" : ")"));
            _claudePath = GUILayout.TextField(_claudePath, 300);
            GUILayout.Space(6);
        }

        GUILayout.Label(claude ? "Endpoint for Jarvis's speech (optional)" : "OpenAI-compatible endpoint", _bold);
        if (claude)
            GUILayout.Label("Claude Code can't hear or talk: Jarvis's speech-to-text and voice still use this endpoint, or "
                + "the Jarvis tab's own speech settings.", _wrap);
        GUILayout.Label("Base URL (e.g. https://api.openai.com/v1, http://localhost:11434/v1)");
        _aiUrl = GUILayout.TextField(_aiUrl, 300);
        GUILayout.Label("API key (stored in plain text in the BepInEx config; empty for local servers)");
        _aiKey = GUILayout.PasswordField(_aiKey, '*', 300);
        if (!claude)
        {
            GUILayout.Label("Model");
            _aiModel = GUILayout.TextField(_aiModel, 120);
        }

        bool dirty = _aiUrl != Settings.AiUrl.Value || _aiKey != Settings.AiApiKey.Value || _aiModel != Settings.AiModel.Value
            || _claudePath != Settings.ClaudePath.Value;
        GUILayout.BeginHorizontal();
        GUI.enabled = dirty;
        if (GUILayout.Button(dirty ? "Save" : "Saved"))
        {
            Settings.AiUrl.Value = _aiUrl.Trim();
            Settings.AiApiKey.Value = _aiKey.Trim();
            Settings.AiModel.Value = _aiModel.Trim();
            Settings.ClaudePath.Value = _claudePath.Trim();
        }
        GUI.enabled = !dirty && Ai.AiClient.Get(Ai.AiClient.TestKey)?.State != Ai.AiClient.State.Asking;
        if (GUILayout.Button("Test", GUILayout.Width(70)))
            Ai.AiClient.Test();
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        Ai.AiClient.Answer? test = Ai.AiClient.Get(Ai.AiClient.TestKey);
        if (test != null)
            GUILayout.Label(test.State == Ai.AiClient.State.Asking ? "Testing... (" + (int)(Time.unscaledTime - test.AskedAt) + " s)"
                : (test.State == Ai.AiClient.State.Done ? "Answered: " : "") + test.Text, _wrap);

        GUILayout.Space(10);
        GUILayout.Label("Ask about the whole lobby", _bold);
        GUILayout.Label("Sends every player's name, numbers and flags (no user IDs or room code) to the AI picked above.", _wrap);
        GUILayout.BeginHorizontal();
        _lobbyQuestion = GUILayout.TextField(_lobbyQuestion, 300);
        if (GUILayout.Button("Ask", GUILayout.Width(70)))
            AiClient.AskAboutLobby(_lobbyQuestion);
        GUILayout.EndHorizontal();
        DrawAnswer(AiClient.Get(AiClient.LobbyKey));
    }

    private void DrawAnswer(AiClient.Answer? answer)
    {
        if (answer == null)
            return;
        string text = answer.State switch
        {
            AiClient.State.Asking => "Asking... (" + (int)(Time.unscaledTime - answer.AskedAt) + " s)",
            _ => answer.Text,
        };
        _answerScroll = GUILayout.BeginScrollView(_answerScroll, GUILayout.Height(150));
        GUILayout.Label(text, _wrap);
        GUILayout.EndScrollView();
    }

    // ------------------------------------------------------------------ jarvis

    private void DrawJarvis()
    {
        Jarvis.JarvisController? jarvis = Jarvis.JarvisController.Instance;
        Settings.JarvisEnabled.Value = GUILayout.Toggle(Settings.JarvisEnabled.Value, " Jarvis voice assistant");
        GUILayout.Label("Hold the button and speak, or tap it to start and tap again to stop. It answers in a voice only you "
            + "hear. Answers come from the AI tab's choice (your endpoint or Claude Code); hearing and speaking use the "
            + "speech settings below.", _wrap);

        GUILayout.Label("Controller button");
        Settings.JarvisButton.Value = GUILayout.Toolbar(Settings.JarvisButton.Value, ButtonNames);
        if (Jarvis.JarvisController.ButtonConflict)
            GUILayout.Label("That is also the record button (Record tab). Pick another one: Jarvis is off until you do.", _wrap);

        Settings.JarvisSpeakInMic.Value = GUILayout.Toggle(Settings.JarvisSpeakInMic.Value,
            " Also speak into my microphone (the players in your room hear Jarvis too)");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Volume", GUILayout.Width(70));
        Settings.JarvisVolume.Value = GUILayout.HorizontalSlider(Settings.JarvisVolume.Value, 0f, 1f);
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        bool nvidia = Jarvis.JarvisController.UseNvidiaSpeech;
        bool windowsOnly = string.Equals(Settings.JarvisSpeechProvider.Value.Trim(), "windows", StringComparison.OrdinalIgnoreCase);
        GUILayout.Label(windowsOnly ? "Speech: Windows' offline recognizer and voices only"
            : nvidia ? "Speech: NVIDIA (Parakeet speech-to-text, Magpie voice), same key as the AI tab"
            : "Speech: OpenAI-compatible /audio/transcriptions and /audio/speech", _bold);
        if (!windowsOnly)
            GUILayout.Label(Jarvis.WindowsSpeech.Available ? "If that fails, Jarvis uses Windows' offline speech instead." : "No offline fallback here (Windows speech isn't available).", _wrap);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Provider", GUILayout.Width(70));
        _jSpeech = GUILayout.TextField(_jSpeech, 10, GUILayout.Width(80));
        GUILayout.Label("auto, openai, nvidia or windows");
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label("NV voice", GUILayout.Width(70));
        _jNvVoice = GUILayout.TextField(_jNvVoice, 80);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label("Voice", GUILayout.Width(70));
        _jVoice = GUILayout.TextField(_jVoice, 60);
        GUILayout.Label("TTS", GUILayout.Width(35));
        _jTts = GUILayout.TextField(_jTts, 60);
        GUILayout.Label("STT", GUILayout.Width(35));
        _jStt = GUILayout.TextField(_jStt, 60);
        GUILayout.EndHorizontal();
        GUILayout.Label("Separate speech URL and key (empty = the AI tab's), for when your chat endpoint has no audio API");
        _jUrl = GUILayout.TextField(_jUrl, 300);
        _jKey = GUILayout.PasswordField(_jKey, '*', 300);
        bool dirty = _jVoice != Settings.JarvisVoice.Value || _jTts != Settings.JarvisTtsModel.Value || _jStt != Settings.JarvisSttModel.Value
            || _jUrl != Settings.JarvisUrl.Value || _jKey != Settings.JarvisApiKey.Value
            || _jSpeech != Settings.JarvisSpeechProvider.Value || _jNvVoice != Settings.JarvisNvidiaVoice.Value;
        GUI.enabled = dirty;
        if (GUILayout.Button(dirty ? "Save" : "Saved"))
        {
            Settings.JarvisVoice.Value = _jVoice.Trim();
            Settings.JarvisTtsModel.Value = _jTts.Trim();
            Settings.JarvisSttModel.Value = _jStt.Trim();
            Settings.JarvisUrl.Value = _jUrl.Trim();
            Settings.JarvisApiKey.Value = _jKey.Trim();
            Settings.JarvisSpeechProvider.Value = _jSpeech.Trim().ToLowerInvariant();
            Settings.JarvisNvidiaVoice.Value = _jNvVoice.Trim();
        }
        GUI.enabled = true;

        GUILayout.Space(6);
        GUILayout.Label("What Jarvis may do (needs a model with tool calls)", _bold);
        Settings.JarvisActions.Value = GUILayout.Toggle(Settings.JarvisActions.Value,
            " Change my colour and name, and put on or take off cosmetics I own");
        Settings.JarvisVision.Value = GUILayout.Toggle(Settings.JarvisVision.Value,
            " See what I see (sends a picture of my view to the AI when a question needs it)");
        if (ClaudeCode.Selected)
        {
            GUILayout.Label("With Claude Code, the same Claude model looks at the picture.", _wrap);
        }
        else
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Vision model", GUILayout.Width(90));
            _jVision = GUILayout.TextField(_jVision, 120);
            if (_jVision != Settings.JarvisVisionModel.Value && GUILayout.Button("Save", GUILayout.Width(70)))
                Settings.JarvisVisionModel.Value = _jVision.Trim();
            GUILayout.EndHorizontal();
            GUILayout.Label("Empty = " + Jarvis.JarvisController.VisionModel, _wrap);
        }
        Settings.JarvisWebSearch.Value = GUILayout.Toggle(Settings.JarvisWebSearch.Value, " Search the web");
        GUILayout.Label("Search: provider (auto, tavily, brave, searxng, wikipedia), API key, SearXNG URL. Now using: "
            + Jarvis.WebSearch.Provider, _wrap);
        GUILayout.BeginHorizontal();
        _sProvider = GUILayout.TextField(_sProvider, 20, GUILayout.Width(90));
        _sKey = GUILayout.PasswordField(_sKey, '*', 200);
        GUILayout.EndHorizontal();
        _sUrl = GUILayout.TextField(_sUrl, 300);
        bool searchDirty = _sProvider != Settings.JarvisSearchProvider.Value || _sKey != Settings.JarvisSearchKey.Value
            || _sUrl != Settings.JarvisSearchUrl.Value;
        GUI.enabled = searchDirty;
        if (GUILayout.Button(searchDirty ? "Save search settings" : "Search settings saved"))
        {
            Settings.JarvisSearchProvider.Value = _sProvider.Trim().ToLowerInvariant();
            Settings.JarvisSearchKey.Value = _sKey.Trim();
            Settings.JarvisSearchUrl.Value = _sUrl.Trim();
        }
        GUI.enabled = true;

        GUILayout.Space(6);
        GUILayout.Label("Type to Jarvis", _bold);
        GUILayout.BeginHorizontal();
        _jAsk = GUILayout.TextField(_jAsk, 300);
        GUI.enabled = jarvis != null;
        if (GUILayout.Button("Ask", GUILayout.Width(70)))
            jarvis!.Ask(_jAsk);
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        GUILayout.Space(6);
        GUILayout.Label("Say it out loud", _bold);
        GUILayout.Label(Settings.JarvisSpeakInMic.Value
            ? "Speaks exactly what you type in Jarvis's voice, no AI. You hear it, and so does your room (Jarvis in mic is on)."
            : "Speaks exactly what you type in Jarvis's voice, no AI. Only you hear it; turn on \"Also speak into my microphone\" above for your room to hear it too.", _wrap);
        GUILayout.BeginHorizontal();
        // Enter speaks too. Checked before the text field, which would otherwise take the key.
        Event e = Event.current;
        bool enter = e.type == EventType.KeyDown && (e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter)
            && GUI.GetNameOfFocusedControl() == "TwistySay";
        GUI.SetNextControlName("TwistySay");
        _jSay = GUILayout.TextField(_jSay, 600);
        GUI.enabled = jarvis != null;
        if ((GUILayout.Button("Speak", GUILayout.Width(70)) || enter) && jarvis != null && _jSay.Trim().Length > 0)
        {
            jarvis.Say(_jSay);
            _jSay = "";
            if (enter)
                e.Use();
        }
        if (GUILayout.Button("Stop", GUILayout.Width(60)))
            jarvis!.Stop();
        GUI.enabled = true;
        GUILayout.EndHorizontal();

        if (jarvis != null)
        {
            GUILayout.Label("State: " + jarvis.State.ToString().ToUpperInvariant());
            if (jarvis.LastHeard.Length > 0)
                GUILayout.Label("You: " + jarvis.LastHeard, _wrap);
            if (jarvis.LastAnswer.Length > 0)
                GUILayout.Label("Jarvis: " + jarvis.LastAnswer, _wrap);
        }
    }

    // ------------------------------------------------------------------ shield

    private void DrawShield()
    {
        Settings.ShieldEnabled.Value = GUILayout.Toggle(Settings.ShieldEnabled.Value, " Shield: protect my game from crash, lag and kick guns");
        GUILayout.Label("It only changes how your game treats what it receives. Nothing is sent, and other players see nothing.", _wrap);
        GUI.enabled = Settings.ShieldEnabled.Value;
        Settings.ShieldBadEvents.Value = GUILayout.Toggle(Settings.ShieldBadEvents.Value,
            " Ignore lag floods, broken lag/crash events, voice chat crashes and floods, and rig-deleting events");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Flood limit: " + Settings.ShieldFloodLimit.Value + " events/s per player", GUILayout.Width(260));
        Settings.ShieldFloodLimit.Value = Mathf.RoundToInt(GUILayout.HorizontalSlider(Settings.ShieldFloodLimit.Value, 60f, 1000f) / 10f) * 10;
        GUILayout.EndHorizontal();
        Settings.ShieldRemoteGrabs.Value = GUILayout.Toggle(Settings.ShieldRemoteGrabs.Value,
            " Ignore guardian grabs from far away (guardian kick and crash)");
        Settings.ShieldAntiKick.Value = GUILayout.Toggle(Settings.ShieldAntiKick.Value,
            " Anti-kick: after someone pushes or throws you, room triggers can't move you for 4 s");
        Settings.ShieldCrashGuard.Value = GUILayout.Toggle(Settings.ShieldCrashGuard.Value,
            " Crash guard: put me back if I'm thrown to an impossible place or speed");
        GUI.enabled = true;
        if (!Protection.EventFirewall.Installed)
            GUILayout.Label("The event firewall couldn't hook into the game (see the BepInEx log), so floods and broken events aren't blocked.", _wrap);

        GUILayout.Space(8);
        GUILayout.Label("Alerts in VR", _bold);
        Settings.HudEnabled.Value = GUILayout.Toggle(Settings.HudEnabled.Value, " Show alerts in a corner of my view");
        GUI.enabled = Settings.HudEnabled.Value;
        Settings.HudCorner.Value = GUILayout.Toolbar(Settings.HudCorner.Value, HudCorners);
        Settings.HudLobbyAlerts.Value = GUILayout.Toggle(Settings.HudLobbyAlerts.Value, " Lobby check a few seconds after I join a room");
        Settings.HudCheaterAlerts.Value = GUILayout.Toggle(Settings.HudCheaterAlerts.Value, " When a player gets flagged later in the room");
        Settings.HudAttackAlerts.Value = GUILayout.Toggle(Settings.HudAttackAlerts.Value, " When the Shield blocks a crash, lag or kick attempt");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Alert about", GUILayout.Width(90));
        Settings.HudAlertLevel.Value = GUILayout.Toolbar(Settings.HudAlertLevel.Value <= 2 ? 1 : 0, HudLevels) == 1 ? 2 : 3;
        GUILayout.EndHorizontal();
        if (GUILayout.Button("Show a test alert", GUILayout.Width(160)))
            Hud.Instance?.Show("TEST ALERT", "THIS IS WHERE ALERTS SHOW", "CHANGE THE CORNER ABOVE", GlassTheme.Good, 5f, true);
        GUI.enabled = true;

        GUILayout.Space(8);
        GUILayout.Label(Protection.Shield.BlockedCount == 0 ? "Nothing blocked yet." : "Blocked this session: " + Protection.Shield.BlockedCount, _bold);
        for (int i = 0; i < Protection.Shield.LogCount; i++)
        {
            Protection.Shield.Entry e = Protection.Shield.LogAt(i);
            GUILayout.Label(e.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture) + "  " + e.Text
                + (e.Who.Length > 0 ? "  (" + e.Who + ")" : "") + (e.Repeats > 1 ? "  x" + e.Repeats : ""), _wrap);
        }
    }

    // ------------------------------------------------------------------ record

    private void DrawRecord()
    {
        Recorder? rec = Recorder.Instance;
        if (rec == null)
        {
            GUILayout.Label("Recorder not running.");
            return;
        }

        if (rec.IsRecording)
        {
            int secs = (int)(Time.unscaledTime - rec.StartedAt);
            GUILayout.Label(string.Format(CultureInfo.InvariantCulture, "RECORDING  {0}:{1:00}{2}", secs / 60, secs % 60,
                rec.VideoActive && rec.DroppedFrames > 0 ? "   (" + rec.DroppedFrames + " frames dropped)" : ""), _bold);
        }
        if (GUILayout.Button(rec.IsRecording ? "Stop recording" : "Start recording", GUILayout.Height(32)))
            rec.Toggle();

        GUI.enabled = !rec.IsRecording;
        Settings.RecordLog.Value = GUILayout.Toggle(Settings.RecordLog.Value, " Evidence log (JSON lines: positions, speed, FPS, flags)");
        Settings.RecordVideo.Value = GUILayout.Toggle(Settings.RecordVideo.Value, " Video (desktop view, needs ffmpeg)");
        GUI.enabled = true;
        Settings.RecordGameAudio.Value = GUILayout.Toggle(Settings.RecordGameAudio.Value, " Game sound in videos (what you hear)");
        Settings.RecordMic.Value = GUILayout.Toggle(Settings.RecordMic.Value, " Your mic in videos (in or out of a room, muted or not)");
        Jarvis.VoiceTap.MuteOthers = GUILayout.Toggle(Jarvis.VoiceTap.MuteOthers, " Mute me for others (videos and Jarvis still hear you)");
        if (Settings.RecordMic.Value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(string.Format(CultureInfo.InvariantCulture, "Mic loudness {0:0.00}x", Settings.MicVolume.Value), GUILayout.Width(140));
            Settings.MicVolume.Value = Mathf.Round(GUILayout.HorizontalSlider(Settings.MicVolume.Value, 0.25f, 4f) * 20f) / 20f;
            GUILayout.EndHorizontal();
        }
        if (rec.Saving)
            GUILayout.Label("Saving the last video (adding its sound)...", _wrap);

        GUILayout.Label("Controller button that toggles recording");
        Settings.RecordButton.Value = GUILayout.Toolbar(Settings.RecordButton.Value, ButtonNames);

        DrawFfmpeg();
        GUILayout.Label("Your own ffmpeg (optional; empty = the one Twisty downloads. Under Proton it must be a Windows build)", _wrap);
        GUILayout.BeginHorizontal();
        _ffmpeg = GUILayout.TextField(_ffmpeg, 300);
        if (_ffmpeg != Settings.FfmpegPath.Value && GUILayout.Button("Save", GUILayout.Width(70)))
            Settings.FfmpegPath.Value = _ffmpeg.Trim();
        GUILayout.EndHorizontal();

        GUILayout.Label("Folder (empty = BepInEx/Twisty/Recordings)");
        GUILayout.BeginHorizontal();
        _folder = GUILayout.TextField(_folder, 300);
        if (_folder != Settings.RecordingFolder.Value && GUILayout.Button("Save", GUILayout.Width(70)))
            Settings.RecordingFolder.Value = _folder.Trim();
        if (GUILayout.Button("Open", GUILayout.Width(70)))
        {
            string folder = Recorder.Folder;
            Directory.CreateDirectory(folder);
            Application.OpenURL(new Uri(Path.GetFullPath(folder)).AbsoluteUri);
        }
        GUILayout.EndHorizontal();

        if (rec.LastLogPath != null)
            GUILayout.Label("Last log: " + rec.LastLogPath, _wrap);
        if (rec.LastVideoPath != null)
            GUILayout.Label("Last video: " + rec.LastVideoPath, _wrap);
        if (!string.IsNullOrEmpty(rec.LastError))
            GUILayout.Label("Problem: " + rec.LastError, _wrap);

        GUILayout.Space(10);
        DrawCamera();
    }

    private void DrawFfmpeg()
    {
        switch (FfmpegSetup.Current)
        {
            case FfmpegSetup.State.Downloading:
                GUILayout.Label(string.Format(CultureInfo.InvariantCulture, "Getting ffmpeg for video: {0:0}% of {1} MB",
                    FfmpegSetup.Progress * 100f, FfmpegSetup.DownloadMb), _wrap);
                return;
            case FfmpegSetup.State.Unpacking:
                GUILayout.Label("Getting ffmpeg for video: unpacking", _wrap);
                return;
        }
        string? exe = FfmpegSetup.Executable;
        if (exe != null)
        {
            GUILayout.Label("Videos are MP4 (H.264), made with " + exe, _wrap);
            return;
        }
        if (FfmpegSetup.Current == FfmpegSetup.State.Failed)
            GUILayout.Label(FfmpegSetup.Error ?? "Getting ffmpeg failed.", _wrap);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Video needs ffmpeg. Twisty gets it the first time you record (" + FfmpegSetup.DownloadMb + " MB, once).", _wrap);
        if (GUILayout.Button("Get it now", GUILayout.Width(90)) && Recorder.Instance != null)
            FfmpegSetup.Begin(Recorder.Instance);
        GUILayout.EndHorizontal();
    }

    private void DrawCamera()
    {
        GUILayout.Label("Hand camera", _bold);
        Settings.CameraEnabled.Value = GUILayout.Toggle(Settings.CameraEnabled.Value,
            " Hold X or A for a second to put the camera in front of you, again to put it away");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Mode", GUILayout.Width(50));
        int mode = GUILayout.Toolbar(Mathf.Clamp(Settings.CameraMode.Value, 0, 2), CameraModes);
        if (mode != Settings.CameraMode.Value)
            Settings.CameraMode.Value = mode;
        GUILayout.EndHorizontal();
        GUILayout.Label("SELFIE: the camera's own lens. 1ST: your view, with the camera in it when it's in front of you. 3RD: behind you. "
            + "LOCK (on the camera) makes it follow you. The mode buttons on the camera change this too.", _wrap);
        GUILayout.BeginHorizontal();
        GUILayout.Label(string.Format(CultureInfo.InvariantCulture, "3RD distance {0:0.0} m", Settings.CameraThirdPersonDistance.Value), GUILayout.Width(140));
        Settings.CameraThirdPersonDistance.Value = Mathf.Round(GUILayout.HorizontalSlider(Settings.CameraThirdPersonDistance.Value, 0.5f, 4f) * 10f) / 10f;
        GUILayout.EndHorizontal();
        if (Settings.CameraEnabled.Value && (!HandCam.HandCamera.Usable(true) || !HandCam.HandCamera.Usable(false)))
            GUILayout.Label("X or A is also the record or Jarvis button, so the camera skips that hand. Pick another button for them to use both.", _wrap);
        Settings.CameraTriggerShutter.Value = GUILayout.Toggle(Settings.CameraTriggerShutter.Value, " The trigger on a hand holding the camera takes a photo");
        GUILayout.BeginHorizontal();
        GUILayout.Label("Nametags and tablet in shots", GUILayout.Width(190));
        int ui = GUILayout.Toolbar(Mathf.Clamp(Settings.CameraTwistyUi.Value, 0, 2), CameraUiModes);
        if (ui != Settings.CameraTwistyUi.Value)
            Settings.CameraTwistyUi.Value = ui;
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        GUILayout.Label("Photos go to " + HandCam.HandCamera.PhotoFolder, _wrap);
        if (GUILayout.Button("Open", GUILayout.Width(70)))
        {
            string folder = HandCam.HandCamera.PhotoFolder;
            Directory.CreateDirectory(folder);
            Application.OpenURL(new Uri(Path.GetFullPath(folder)).AbsoluteUri);
        }
        GUILayout.EndHorizontal();
        HandCam.HandCamera? cam = HandCam.HandCamera.Instance;
        if (cam != null && cam.LastPhotoPath != null)
            GUILayout.Label("Last photo: " + cam.LastPhotoPath, _wrap);
    }
}
