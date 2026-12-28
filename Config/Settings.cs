using BepInEx.Configuration;
using UnityEngine;

namespace Twisty.Config;

/// <summary>
/// All persisted user settings (BepInEx/config/com.hoovi1234.twisty.cfg).
/// Entries are bound once in <see cref="Init"/> from <c>Plugin.Awake</c>; every entry is non-null afterwards.
/// </summary>
public static class Settings
{
    private const string NametagSection = "Nametags";
    private const string DetectionSection = "Detection";
    private const string EnvironmentSection = "Environment";
    private const string TabletSection = "Tablet";
    private const string ThemeSection = "Theme";
    private const string DesktopSection = "Desktop";
    private const string AiSection = "AI";
    private const string RecordingSection = "Recording";
    private const string JarvisSection = "Jarvis";
    private const string CameraSection = "Camera";
    private const string ShieldSection = "Shield";
    private const string HudSection = "Hud";
    private const string ShareSection = "Share";

    // Nametags
    public static ConfigEntry<bool> NametagsEnabled = null!;
    public static ConfigEntry<bool> NametagShowPlatform = null!;
    public static ConfigEntry<bool> NametagShowFps = null!;
    public static ConfigEntry<bool> NametagShowFlags = null!;
    public static ConfigEntry<float> NametagMaxDistance = null!;
    public static ConfigEntry<float> NametagScale = null!;

    // Detection
    public static ConfigEntry<int> LowFpsThreshold = null!;
    public static ConfigEntry<int> BannableFpsThreshold = null!;
    private static ConfigEntry<int> ConfigVersion = null!;
    public static ConfigEntry<float> LowFpsSeconds = null!;
    public static ConfigEntry<bool> FlagUnknownProperties = null!;

    // Environment (persisted)
    public static ConfigEntry<bool> ForceTime = null!;
    public static ConfigEntry<int> ForcedTimeIndex = null!;
    public static ConfigEntry<bool> ForceWeather = null!;
    public static ConfigEntry<bool> ForcedRain = null!;

    // Tablet / laser
    public static ConfigEntry<float> TabletScale = null!;
    public static ConfigEntry<bool> HapticsEnabled = null!;
    public static ConfigEntry<bool> UiSounds = null!;
    public static ConfigEntry<bool> StickCursor = null!;
    public static ConfigEntry<bool> MenuFollow = null!;
    public static ConfigEntry<bool> MenuHandheld = null!;
    public static ConfigEntry<bool> MenuHandLock = null!;
    public static ConfigEntry<string> MenuHandLockPlace = null!;
    public static ConfigEntry<bool> InspectHologram = null!;
    public static ConfigEntry<int> InspectRange = null!;

    // Theme
    public static ConfigEntry<int> ThemeStyle = null!;
    public static ConfigEntry<string> AccentColor = null!;
    public static ConfigEntry<string> SakuraaAccent = null!;
    public static ConfigEntry<string> WoodAccent = null!;
    public static ConfigEntry<int> TextWeight = null!;

    // Desktop window
    public static ConfigEntry<KeyCode> DesktopToggleKey = null!;
    public static ConfigEntry<KeyCode> MirrorToggleKey = null!;

    // AI (OpenAI-compatible chat completions)
    public static ConfigEntry<string> AiUrl = null!;
    public static ConfigEntry<string> AiApiKey = null!;
    public static ConfigEntry<string> AiModel = null!;
    public static ConfigEntry<int> AiProvider = null!;
    public static ConfigEntry<string> ClaudeModel = null!;
    public static ConfigEntry<string> ClaudePath = null!;

    // Recording
    public static ConfigEntry<bool> JarvisEnabled = null!;
    public static ConfigEntry<int> JarvisButton = null!;
    public static ConfigEntry<bool> JarvisSpeakInMic = null!;
    public static ConfigEntry<float> JarvisVolume = null!;
    public static ConfigEntry<string> JarvisVoice = null!;
    public static ConfigEntry<string> JarvisTtsModel = null!;
    public static ConfigEntry<string> JarvisSttModel = null!;
    public static ConfigEntry<string> JarvisUrl = null!;
    public static ConfigEntry<string> JarvisApiKey = null!;
    public static ConfigEntry<string> JarvisSpeechProvider = null!;
    public static ConfigEntry<string> JarvisNvidiaVoice = null!;
    public static ConfigEntry<string> JarvisNvidiaTtsUrl = null!;
    public static ConfigEntry<string> JarvisNvidiaSttUrl = null!;
    public static ConfigEntry<string> JarvisLanguage = null!;
    public static ConfigEntry<bool> JarvisActions = null!;
    public static ConfigEntry<bool> JarvisWebSearch = null!;
    public static ConfigEntry<bool> JarvisVision = null!;
    public static ConfigEntry<string> JarvisVisionModel = null!;
    public static ConfigEntry<string> JarvisSearchProvider = null!;
    public static ConfigEntry<string> JarvisSearchKey = null!;
    public static ConfigEntry<string> JarvisSearchUrl = null!;

    public static ConfigEntry<bool> ShieldEnabled = null!;
    public static ConfigEntry<bool> ShieldBadEvents = null!;
    public static ConfigEntry<bool> ShieldRemoteGrabs = null!;
    public static ConfigEntry<bool> ShieldAntiKick = null!;
    public static ConfigEntry<bool> ShieldCrashGuard = null!;
    public static ConfigEntry<int> ShieldFloodLimit = null!;

    public static ConfigEntry<bool> ShareEnabled = null!;

    public static ConfigEntry<bool> HudEnabled = null!;
    public static ConfigEntry<int> HudCorner = null!;
    public static ConfigEntry<bool> HudLobbyAlerts = null!;
    public static ConfigEntry<bool> HudCheaterAlerts = null!;
    public static ConfigEntry<bool> HudAttackAlerts = null!;
    public static ConfigEntry<int> HudAlertLevel = null!;

    public static ConfigEntry<bool> CameraEnabled = null!;
    public static ConfigEntry<float> CameraHoldSeconds = null!;
    public static ConfigEntry<int> CameraFov = null!;
    public static ConfigEntry<int> CameraSmooth = null!;
    public static ConfigEntry<int> CameraPhotoHeight = null!;
    public static ConfigEntry<bool> CameraTriggerShutter = null!;
    public static ConfigEntry<int> CameraTwistyUi = null!;
    public static ConfigEntry<string> CameraFolder = null!;
    public static ConfigEntry<int> CameraMode = null!;
    public static ConfigEntry<float> CameraThirdPersonDistance = null!;

    public static ConfigEntry<int> RecordButton = null!;
    public static ConfigEntry<bool> RecordLog = null!;
    public static ConfigEntry<bool> RecordVideo = null!;
    public static ConfigEntry<string> FfmpegPath = null!;
    public static ConfigEntry<string> RecordingFolder = null!;
    public static ConfigEntry<int> VideoFps = null!;
    public static ConfigEntry<int> VideoHeight = null!;
    public static ConfigEntry<int> VideoFlip = null!;
    public static ConfigEntry<bool> RecordGameAudio = null!;
    public static ConfigEntry<bool> RecordMic = null!;
    public static ConfigEntry<float> MicVolume = null!;

    private static bool s_initialized;

    public static void Init(ConfigFile cfg)
    {
        if (s_initialized)
            return;
        s_initialized = true;

        NametagsEnabled = cfg.Bind(NametagSection, "Enabled", true,
            "Show a nametag above every other player.");
        NametagShowPlatform = cfg.Bind(NametagSection, "ShowPlatform", true,
            "Show the detected platform (Steam / Oculus PC / Quest) on nametags.");
        NametagShowFps = cfg.Bind(NametagSection, "ShowFps", true,
            "Show the player's reported frame rate on nametags.");
        NametagShowFlags = cfg.Bind(NametagSection, "ShowFlags", true,
            "Show a suspicion badge on nametags when a player has detection flags.");
        NametagMaxDistance = cfg.Bind(NametagSection, "MaxDistance", 28f,
            new ConfigDescription("Hide nametags of players farther than this (metres).",
                new AcceptableValueRange<float>(2f, 500f)));
        NametagScale = cfg.Bind(NametagSection, "Scale", 1f,
            new ConfigDescription("Nametag size multiplier.",
                new AcceptableValueRange<float>(0.25f, 4f)));

        LowFpsThreshold = cfg.Bind(DetectionSection, "LowFpsThreshold", 72,
            new ConfigDescription("Reported FPS strictly below this counts as low (Suspicious).",
                new AcceptableValueRange<int>(1, 240)));
        BannableFpsThreshold = cfg.Bind(DetectionSection, "BannableFpsThreshold", 60,
            new ConfigDescription("Reported FPS at or below this is bannable in Gorilla Tag (flagged as Likely).",
                new AcceptableValueRange<int>(1, 240)));
        LowFpsSeconds = cfg.Bind(DetectionSection, "LowFpsSeconds", 4f,
            new ConfigDescription("How long (seconds) FPS must stay low before the player is flagged.",
                new AcceptableValueRange<float>(0.5f, 120f)));
        FlagUnknownProperties = cfg.Bind(DetectionSection, "FlagUnknownProperties", true,
            "Flag players whose Photon custom properties contain keys the vanilla game never uses (often other mods; informational only).");

        // Config migration. v1 shipped with a low-FPS default of 45; anything at or below 60 is bannable, so
        // move untouched v1 defaults up to the new 72 default.
        ConfigVersion = cfg.Bind("Internal", "ConfigVersion", 1, "Used for settings migration. Do not edit.");
        if (ConfigVersion.Value < 2)
        {
            if (LowFpsThreshold.Value == 45)
                LowFpsThreshold.Value = 72;
            ConfigVersion.Value = 2;
        }

        ForceTime = cfg.Bind(EnvironmentSection, "ForceTime", false,
            "Force a fixed time of day (client side only).");
        ForcedTimeIndex = cfg.Bind(EnvironmentSection, "ForcedTimeIndex", 4,
            new ConfigDescription("Time-of-day slot to force (4 = noon).",
                new AcceptableValueRange<int>(0, 9)));
        ForceWeather = cfg.Bind(EnvironmentSection, "ForceWeather", false,
            "Force the weather (client side only).");
        ForcedRain = cfg.Bind(EnvironmentSection, "ForcedRain", false,
            "Forced weather: true = rain, false = clear skies.");

        TabletScale = cfg.Bind(TabletSection, "Scale", 1f,
            new ConfigDescription("Size of the floating menu (and the hand camera).",
                new AcceptableValueRange<float>(0.8f, 2f)));
        HapticsEnabled = cfg.Bind(TabletSection, "Haptics", true,
            "Controller vibration feedback for menu clicks and laser selection.");
        UiSounds = cfg.Bind(TabletSection, "UiSounds", true,
            "Soft clicks when the laser hovers or presses a menu button, and a sound when the menu opens and closes. Only you hear them.");
        StickCursor = cfg.Bind(TabletSection, "StickCursor", true,
            "While the menu is out, the thumbstick of the controller you opened it with moves a cursor on it, and that controller's trigger "
            + "clicks. That stick doesn't turn you meanwhile; the other one still does. Off: the sticks are left alone.");
        MenuFollow = cfg.Bind(TabletSection, "FollowView", true,
            "The floating menu drifts back in front of you when you turn away from it. Off: it stays where it opened until you press Y or B.");
        MenuHandheld = cfg.Bind(TabletSection, "Handheld", true,
            "Hold the menu in your hand (off: it floats in front of you): Y holds it in the left hand, B in the right. "
            + "Point at it with the other hand's laser, or press its buttons with that hand's fingertip. The menu's THEME page switches it.");
        MenuHandLock = cfg.Bind(TabletSection, "HandLock", false,
            "With Handheld: the menu is fixed to the hand holding it, so it turns when you turn that hand. It keeps the angle it had when you "
            + "switched this on. Off: it always turns to face you. The menu's THEME page switches it.");
        MenuHandLockPlace = cfg.Bind(TabletSection, "HandLockPlace", "",
            "Where HandLock holds the menu in your hand: position and rotation, as held in the left hand (the right hand mirrors it). "
            + "Written when you switch HAND LOCK on. Empty: taken once, the next time the menu opens.");
        InspectHologram = cfg.Bind(TabletSection, "InspectHologram", true,
            "The card beside the Inspect page shows the player as a 3D hologram in the terrain around them. Off: a 2D live camera view. The card's VIEW button switches it.");
        InspectRange = cfg.Bind(TabletSection, "InspectRange", 1,
            new ConfigDescription("How much of the player's surroundings the Inspect card shows: 0 close, 1 4 m, 2 10 m, 3 20 m. The card's RANGE button changes it.",
                new AcceptableValueRange<int>(0, 3)));

        ThemeStyle = cfg.Bind(ThemeSection, "Style", 2,
            new ConfigDescription("Look of the menu, the inspect card, the hand camera and the nametags: 0 Twisty, 1 Sakuraa, 2 Wood. The menu's THEME page switches it.",
                new AcceptableValueRange<int>(0, 2)));
        AccentColor = cfg.Bind(ThemeSection, "AccentColor", "#EB2B36",
            "Accent colour of the Twisty theme (glass UI and laser), as #RRGGBB. The menu's THEME page changes it.");
        SakuraaAccent = cfg.Bind(ThemeSection, "SakuraaAccent", "#B45CD6",
            "Accent colour of the Sakuraa theme (selected buttons, page titles and laser), as #RRGGBB. The menu's THEME page changes it.");
        WoodAccent = cfg.Bind(ThemeSection, "WoodAccent", "#EB2B36",
            "Accent colour of the Wood theme (buttons that are on, and the laser), as #RRGGBB. The menu's THEME page changes it.");
        TextWeight = cfg.Bind(ThemeSection, "TextWeight", 1,
            new ConfigDescription("UI text thickness: 0 = normal, 1 = bold, 2 = heavy.",
                new AcceptableValueRange<int>(0, 2)));

        DesktopToggleKey = cfg.Bind(DesktopSection, "ToggleKey", KeyCode.F2,
            "Key that shows or hides the desktop window (the game window must have focus).");
        MirrorToggleKey = cfg.Bind(DesktopSection, "MirrorToggleKey", KeyCode.F3,
            "Key that shows or hides the clickable desktop mirror of the floating menu.");

        AiUrl = cfg.Bind(AiSection, "Url", "",
            "OpenAI-compatible API base URL, e.g. https://api.openai.com/v1 or http://localhost:11434/v1. "
            + "\"/chat/completions\" is added unless the URL already ends with it. Empty = AI off.");
        AiApiKey = cfg.Bind(AiSection, "ApiKey", "",
            "API key, sent as a Bearer token. Stored in plain text in this file. Leave empty for local servers that need none.");
        AiModel = cfg.Bind(AiSection, "Model", "gpt-4o-mini",
            "Model name sent with each request.");
        AiProvider = cfg.Bind(AiSection, "Provider", 0,
            new ConfigDescription("Who answers Ask AI and Jarvis: 0 = the OpenAI-compatible endpoint (Url, ApiKey, Model), "
                + "1 = Claude Code installed on this PC, with its own sign-in (no key here). Jarvis's speech still uses the "
                + "endpoint or the Jarvis speech settings.",
                new AcceptableValueRange<int>(0, 1)));
        ClaudeModel = cfg.Bind(AiSection, "ClaudeModel", "haiku",
            "Model for Claude Code: haiku (fastest) or sonnet (smarter). Any model name Claude Code accepts works.");
        ClaudePath = cfg.Bind(AiSection, "ClaudePath", "",
            "Path to the claude program. Empty = find it (~/.local/bin/claude on Linux, claude.exe on Windows). "
            + "Under Proton this is a Linux path.");

        JarvisEnabled = cfg.Bind(JarvisSection, "Enabled", true,
            "Voice assistant: hold (or tap) the Jarvis button, speak, and hear a spoken answer. Uses the AI endpoint.");
        JarvisButton = cfg.Bind(JarvisSection, "Button", 3,
            new ConfigDescription("Controller button that talks to Jarvis: 0 none, 1 X, 2 A, 3 left stick click, 4 right stick click. "
                + "Hold it while you speak, or tap it once to start and again to stop.", new AcceptableValueRange<int>(0, 4)));
        JarvisSpeakInMic = cfg.Bind(JarvisSection, "SpeakInMic", false,
            "Also play Jarvis's voice into your microphone, so the players in your room hear it. Off: only you hear it.");
        JarvisVolume = cfg.Bind(JarvisSection, "Volume", 1f,
            new ConfigDescription("Volume of Jarvis's voice for you (0..1).", new AcceptableValueRange<float>(0f, 1f)));
        JarvisVoice = cfg.Bind(JarvisSection, "Voice", "fable",
            "Text-to-speech voice name, e.g. alloy, echo, fable, onyx, nova or shimmer for OpenAI.");
        JarvisTtsModel = cfg.Bind(JarvisSection, "TtsModel", "tts-1",
            "Text-to-speech model, sent to <url>/audio/speech.");
        JarvisSttModel = cfg.Bind(JarvisSection, "SttModel", "whisper-1",
            "Speech-to-text model, sent to <url>/audio/transcriptions.");
        JarvisUrl = cfg.Bind(JarvisSection, "Url", "",
            "Base URL for speech-to-text and text-to-speech. Empty = the AI Url. Use this when your chat endpoint has no audio API.");
        JarvisApiKey = cfg.Bind(JarvisSection, "ApiKey", "",
            "API key for Url above (plain text). Empty = the AI ApiKey.");
        JarvisSpeechProvider = cfg.Bind(JarvisSection, "SpeechProvider", "auto",
            "Speech API style: auto, openai, nvidia or windows. auto picks nvidia when the speech URL (or the AI Url) is an "
            + "nvidia.com address, so NVIDIA NIM users get NVIDIA's own speech models with the same API key. When the speech "
            + "service fails, Jarvis falls back to Windows' own offline speech recognizer and voices; windows uses only those "
            + "(nothing is sent anywhere for speech). Not under Wine/Proton.");
        JarvisNvidiaVoice = cfg.Bind(JarvisSection, "NvidiaVoice", "Magpie-Multilingual.EN-US.Aria",
            "NVIDIA Magpie voice, e.g. Magpie-Multilingual.EN-US.Aria, .Mia or .Sofia; .Jason, .Leo or .Ray for a male voice.");
        JarvisNvidiaTtsUrl = cfg.Bind(JarvisSection, "NvidiaTtsUrl",
            "https://877104f7-e885-42b9-8de8-f6e4c6303969.invocation.api.nvcf.nvidia.com/v1/audio/synthesize",
            "NVIDIA text-to-speech endpoint (Magpie TTS multilingual on build.nvidia.com).");
        JarvisNvidiaSttUrl = cfg.Bind(JarvisSection, "NvidiaSttUrl",
            "https://1598d209-5e27-4d3c-8079-4751568b1081.invocation.api.nvcf.nvidia.com/v1/audio/transcriptions",
            "NVIDIA speech-to-text endpoint (Parakeet CTC 1.1B ASR on build.nvidia.com).");
        JarvisLanguage = cfg.Bind(JarvisSection, "Language", "en-US",
            "Language code for NVIDIA speech, e.g. en-US.");
        JarvisActions = cfg.Bind(JarvisSection, "Actions", true,
            "Let Jarvis change your colour and name and put on or take off cosmetics you own, when you ask it to. "
            + "It uses the game's computer and wardrobe code, so the game's name check and ownership rules apply.");
        JarvisWebSearch = cfg.Bind(JarvisSection, "WebSearch", true,
            "Let Jarvis search the web to answer questions. Needs an AI model that supports tool calls.");
        JarvisVision = cfg.Bind(JarvisSection, "Vision", true,
            "Let Jarvis see what you see. When a question needs it, a picture of your view (taken as you ask) is sent to "
            + "the AI endpoint. It shows whatever is in view, including other players' names and any visible room code.");
        JarvisVisionModel = cfg.Bind(JarvisSection, "VisionModel", "",
            "Model that looks at the picture, at the AI Url. Empty = auto: nvidia/nemotron-3-nano-omni-30b-a3b-reasoning "
            + "on NVIDIA (the Ultra models can't see), otherwise the AI model.");
        JarvisSearchProvider = cfg.Bind(JarvisSection, "SearchProvider", "auto",
            "auto, tavily, brave, searxng or wikipedia. auto: Tavily for a tvly- key, Brave for any other key, "
            + "SearXNG when SearchUrl is set, else Wikipedia plus DuckDuckGo instant answers (no key, facts only).");
        JarvisSearchKey = cfg.Bind(JarvisSection, "SearchKey", "",
            "Tavily or Brave Search API key (plain text).");
        JarvisSearchUrl = cfg.Bind(JarvisSection, "SearchUrl", "",
            "Base URL of a SearXNG server with JSON output enabled, e.g. http://localhost:8888.");

        ShieldEnabled = cfg.Bind(ShieldSection, "Enabled", true,
            "Protects your game from crash, lag and kick attacks by mod menus. Only changes how your game treats what it receives; sends nothing.");
        ShieldBadEvents = cfg.Bind(ShieldSection, "BlockBadEvents", true,
            "Ignore network event floods, broken lag/crash events, voice chat floods (deafen guns) and events that delete other players' rigs.");
        ShieldRemoteGrabs = cfg.Bind(ShieldSection, "BlockRemoteGrabs", true,
            "Ignore guardian grabs from a guardian whose hand is nowhere near you (the guardian kick and crash).");
        ShieldAntiKick = cfg.Bind(ShieldSection, "AntiKick", true,
            "For a few seconds after another player pushes, throws or launches you, room-join and disconnect triggers can't move you to another room.");
        ShieldCrashGuard = cfg.Bind(ShieldSection, "CrashGuard", true,
            "If your position or speed becomes impossible (infinite, or hundreds of m/s), put you back where you were.");
        ShieldFloodLimit = cfg.Bind(ShieldSection, "FloodLimit", 150,
            new ConfigDescription("Network events per second one player may send you before the rest are ignored for a few seconds (movement updates don't count).",
                new AcceptableValueRange<int>(60, 1000)));

        ShareEnabled = cfg.Bind(ShareSection, "Enabled", true,
            "Twisty users in the same room see each other's menu, hand camera and demo bots. On: Twisty tells the room that you use it "
            + "(a player property anyone there can read) and sends the other Twisty users where those are and which theme they have, never "
            + "what is on the menu or what the camera sees. Off: sends nothing, and shows you nobody else's.");

        HudEnabled = cfg.Bind(HudSection, "Enabled", true,
            "Alerts in a corner of your view: cheaters in the lobby, and crash/lag/kick attempts the Shield blocked.");
        HudCorner = cfg.Bind(HudSection, "Corner", 1,
            new ConfigDescription("Where alerts show: 0 top left, 1 top right, 2 bottom left, 3 bottom right.", new AcceptableValueRange<int>(0, 3)));
        HudLobbyAlerts = cfg.Bind(HudSection, "LobbyCheck", true,
            "A few seconds after you join a room: who is flagged, or that nobody is.");
        HudCheaterAlerts = cfg.Bind(HudSection, "CheaterAlerts", true,
            "Alert when a player becomes flagged later in the room.");
        HudAttackAlerts = cfg.Bind(HudSection, "AttackAlerts", true,
            "Alert when the Shield blocks a crash, lag or kick attempt.");
        HudAlertLevel = cfg.Bind(HudSection, "AlertLevel", 3,
            new ConfigDescription("Who counts as flagged for alerts: 3 likely cheaters only, 2 suspicious too.", new AcceptableValueRange<int>(2, 3)));

        CameraEnabled = cfg.Bind(CameraSection, "Enabled", true,
            "Hold X or A to put the camera in front of you; hold again to put it away (or bring it back if it is far away).");
        CameraHoldSeconds = cfg.Bind(CameraSection, "HoldSeconds", 1f,
            new ConfigDescription("How long to hold X or A to take out, bring back or put away the camera.", new AcceptableValueRange<float>(0.3f, 3f)));
        CameraFov = cfg.Bind(CameraSection, "Fov", 70,
            new ConfigDescription("Field of view in degrees (the FOV buttons on the camera step by 10).", new AcceptableValueRange<int>(20, 110)));
        CameraSmooth = cfg.Bind(CameraSection, "Smooth", 2,
            new ConfigDescription("How much the lens smooths out shaky movement: 0 off, 5 most.", new AcceptableValueRange<int>(0, 5)));
        CameraPhotoHeight = cfg.Bind(CameraSection, "PhotoHeight", 1080,
            new ConfigDescription("Photo height in pixels (16:9).", new AcceptableValueRange<int>(360, 2160)));
        CameraTriggerShutter = cfg.Bind(CameraSection, "TriggerShutter", true,
            "The trigger on a hand holding the camera by a handle takes a photo.");
        CameraTwistyUi = cfg.Bind(CameraSection, "TwistyUi", 1,
            new ConfigDescription("Where Twisty's nametags and tablet show in the camera's photos and videos: 0 never, 1 SELFIE and LOCK, "
                + "2 every mode. Alerts and Jarvis's caption only ever show in 1ST, where they are part of what you see.", new AcceptableValueRange<int>(0, 2)));
        if (ConfigVersion.Value < 3)
        {
            // 1.7.0's Camera.ShowTwistyUi (on = in every shot) became Camera.TwistyUi.
            var old = new ConfigDefinition(CameraSection, "ShowTwistyUi");
            if (cfg.Bind(old, false).Value)
                CameraTwistyUi.Value = 2;
            cfg.Remove(old);
            ConfigVersion.Value = 3;
        }
        CameraFolder = cfg.Bind(CameraSection, "Folder", "",
            "Where photos go. Empty = BepInEx/Twisty/Photos. Camera videos go to the recording folder.");
        CameraMode = cfg.Bind(CameraSection, "Mode", 0,
            new ConfigDescription("Where the camera's picture comes from: 0 SELFIE (its own lens, in your hands or where you leave it), 1 1ST (your eyes), "
                + "2 3RD (behind you). LOCK isn't kept between games.", new AcceptableValueRange<int>(0, 2)));
        CameraThirdPersonDistance = cfg.Bind(CameraSection, "ThirdPersonDistance", 1.5f,
            new ConfigDescription("How far behind you (metres, at normal size) the 3RD view is. Walls pull it closer.", new AcceptableValueRange<float>(0.5f, 4f)));

        RecordButton = cfg.Bind(RecordingSection, "Button", 0,
            new ConfigDescription("Controller button that starts/stops recording: 0 none, 1 X, 2 A, 3 left stick click, 4 right stick click.",
                new AcceptableValueRange<int>(0, 4)));
        RecordLog = cfg.Bind(RecordingSection, "Log", true,
            "Record an evidence log (players' positions, speed, FPS, flags) as JSON lines.");
        RecordVideo = cfg.Bind(RecordingSection, "Video", true,
            "Record the desktop view to an MP4 (H.264, with ffmpeg).");
        FfmpegPath = cfg.Bind(RecordingSection, "FfmpegPath", "",
            "ffmpeg executable for video. Empty (or just ffmpeg) = the copy Twisty downloads to BepInEx/Twisty/ffmpeg the first time "
            + "you record, or one on PATH. A path of your own must be a Windows build, also on Linux under Proton.");
        RecordingFolder = cfg.Bind(RecordingSection, "Folder", "",
            "Where recordings go. Empty = BepInEx/Twisty/Recordings.");
        VideoFps = cfg.Bind(RecordingSection, "VideoFps", 30,
            new ConfigDescription("Video frame rate.", new AcceptableValueRange<int>(10, 60)));
        VideoHeight = cfg.Bind(RecordingSection, "VideoHeight", 720,
            new ConfigDescription("Video height in pixels (width follows the window's aspect ratio).", new AcceptableValueRange<int>(240, 2160)));
        VideoFlip = cfg.Bind(RecordingSection, "VideoFlip", 0,
            new ConfigDescription("Vertical flip of the video: 0 auto, 1 flip, 2 don't flip. Change this if videos come out upside down.",
                new AcceptableValueRange<int>(0, 2)));
        RecordGameAudio = cfg.Bind(RecordingSection, "GameAudio", true,
            "Record what you hear in the game into videos (the screen's and the camera's).");
        RecordMic = cfg.Bind(RecordingSection, "MicAudio", true,
            "Record your microphone into videos: the game's voice chat in a room, or Twisty opens the mic itself outside a room, while "
            + "the game has you muted and while push-to-talk is up. MUTE on the camera mutes you for others only. "
            + "The MIC button on the camera switches this too.");
        MicVolume = cfg.Bind(RecordingSection, "MicVolume", 1f,
            new ConfigDescription("Loudness of your microphone in videos, against the game sound (1 = as recorded).", new AcceptableValueRange<float>(0.25f, 4f)));
    }
}
