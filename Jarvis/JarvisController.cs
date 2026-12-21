using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using Newtonsoft.Json.Linq;
using Photon.Voice;
using Photon.Voice.Unity;
using Twisty.Ai;
using Twisty.Config;
using Twisty.Input;
using Twisty.Players;
using UnityEngine;
using UnityEngine.Networking;

namespace Twisty.Jarvis;

/// <summary>
/// Jarvis, a push-to-talk voice assistant. Hold the Jarvis button (default: left stick click) and speak, or tap it to
/// start and tap again to stop. The recording goes to the speech-to-text API, the words go to the AI chat endpoint
/// with a short summary of the lobby, and the answer comes back as speech that only this player hears, unless
/// <see cref="Settings.JarvisSpeakInMic"/> also plays it into the game's voice chat. With tools the model can change
/// your colour, name and cosmetics, search the web and look at your view (<see cref="ViewCapture"/>).
/// <para>
/// The microphone is read through a <see cref="VoiceTap"/> on the game's own voice stream, so it is never opened
/// twice. Outside a room (no voice stream) Unity's microphone is used directly. Requests run as coroutines on the
/// main thread; a new press cancels whatever is in flight.
/// </para>
/// <para>Sent data: the recorded speech (only while the button is held), the transcript, the last few exchanges
/// (forgotten on every room join) and players' display names, platforms, FPS and flag names. Not sent: user IDs, the
/// room code. The one exception is a vision picture, sent only when the model asks to look: it holds whatever is in
/// view.</para>
/// </summary>
public sealed class JarvisController : MonoBehaviour
{
    internal enum Phase { Idle, Listening, Transcribing, Thinking, Speaking }

    public static JarvisController? Instance { get; private set; }

    private const int MaxListenSeconds = 20;
    private const float TapSeconds = 0.35f;
    private const float MinSpeechSeconds = 0.3f;
    private const int TimeoutSeconds = 45;
    private const int MaxHistory = 6;
    private const int MaxSpokenChars = 600;
    private const string NvidiaVisionModel = "nvidia/nemotron-3-nano-omni-30b-a3b-reasoning";
    private const int MaxToolRounds = 4;

    private const string SystemPrompt =
        "You are Jarvis, a voice assistant built into Twisty, a client-side Gorilla Tag mod that checks other players "
        + "for cheating. The player hears you through their headset, so answer in one to three short spoken sentences: "
        + "plain words, no lists, no markdown, no emojis, no links. Be calm, polite and a little dry-witted. You cannot "
        + "change other players or the mod's settings; when asked to do something you have no tool for, say how the "
        + "player can do it. Use the lobby information when a question is about the players. The mod's flags are "
        + "signals, not proof.";

    private const string ToolPrompt =
        " You have tools. Use them only when the player asks, then say briefly what happened, including when the game "
        + "refused. Never pick an offensive name. Summarise web results in your own words and never read out links.";

    private const string SightPrompt =
        " You can't see anything unless you call the look tool; call it whenever the question is about what is around "
        + "the player or what they are looking at.";

    private const string VisionPrompt =
        "You are the eyes of a voice assistant. The picture is what a Gorilla Tag player sees in VR right now. Answer "
        + "the question about it in a few plain sentences. The gorillas are other players; floating labels above them "
        + "are name tags (name, platform, FPS, number of cheat flags). Say so if you can't tell.";

    private const string TtsInstructions = "Speak as Jarvis: a calm, polite, slightly dry-witted British AI butler, at a brisk pace.";

    internal Phase State { get; private set; }
    /// <summary>What Jarvis last heard (the transcript), for the desktop window.</summary>
    internal string LastHeard { get; private set; } = "";
    /// <summary>Jarvis's last answer, or the last problem.</summary>
    internal string LastAnswer { get; private set; } = "";

    private readonly List<KeyValuePair<string, string>> _history = new();
    private string _room = "";
    private int _lobby;   // counts room joins; a question asked in an earlier lobby isn't remembered
    private bool _prevHeld;
    private float _pressedAt;
    private bool _toggleMode;
    private float _listenStart;
    private int _request;

    private LocalVoice? _tappedVoice;
    private VoiceTap? _tap;
    private bool _unityMic;   // listening through LocalMic (no room voice to tap)

    private AudioSource _source = null!;
    private AudioClip? _speech;
    private JarvisCaption? _caption;
    private ViewCapture? _view;
    private ViewCapture.Shot? _shot;   // taken as the current question was asked

    private void Awake()
    {
        Instance = this;
        _source = gameObject.AddComponent<AudioSource>();
        _source.playOnAwake = false;
        _source.spatialBlend = 0f;   // 2D: in your ears only, never positional in the world
        _source.bypassReverbZones = true;
        _source.priority = 0;
    }

    private void OnDestroy()
    {
        CancelAll();
        _view?.Destroy();
        _caption?.Destroy();
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        try
        {
            TrackRoom();
            TrackVoice();
            PollButton();
            if (State == Phase.Listening)
                TickListening();
            else if (State == Phase.Speaking && !_source.isPlaying && (_tap == null || !_tap.Injecting))
                FinishSpeaking();
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.Update", ex);
        }
    }

    private void LateUpdate()
    {
        try
        {
            _caption?.Follow();
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.Caption", ex);
        }
    }

    // ------------------------------------------------------------------ public API (desktop window)

    /// <summary>True when the button binding is the same as the record button (Jarvis then stays off).</summary>
    internal static bool ButtonConflict
    {
        get
        {
            int j = Settings.JarvisButton != null ? Settings.JarvisButton.Value : 0;
            int r = Settings.RecordButton != null ? Settings.RecordButton.Value : 0;
            return j != 0 && j == r;
        }
    }

    /// <summary>Asks Jarvis a typed question (skips speech-to-text).</summary>
    internal void Ask(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
            return;
        CancelAll();
        if (!CheckConfigured())
            return;
        TakeView();
        StartCoroutine(Pipeline(null, text, _request));
    }

    /// <summary>
    /// Speaks <paramref name="text"/> exactly as typed in Jarvis's voice, without asking the AI: your ears, and also
    /// your voice chat when "Jarvis in mic" is on. Uses the same speech endpoint and voice as Jarvis's answers.
    /// </summary>
    internal void Say(string text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0)
            return;
        CancelAll();
        if (!CheckConfigured())
            return;
        StartCoroutine(SayPipeline(text, _request));
    }

    /// <summary>Stops whatever Jarvis is saying or doing.</summary>
    internal void Stop()
    {
        CancelAll();
        _caption?.HideAfter(0f);
    }

    private IEnumerator SayPipeline(string text, int id)
    {
        LastHeard = "";
        LastAnswer = text;
        State = Phase.Thinking;
        Caption().Show(text, JarvisCaption.Tone.Dim, 0f);
        byte[]? audio = null;
        string? error = null;
        yield return Speech(text, bytes => audio = bytes, err => error = err);
        if (id != _request)
            yield break;
        if (audio == null)
        {
            Fail("No voice: " + error);
            yield break;
        }
        Caption().Show(text, JarvisCaption.Tone.Normal, 0f);
        Play(audio, text);
    }

    // ------------------------------------------------------------------ microphone

    /// <summary>Puts a tap on the game's outgoing voice whenever a new voice stream appears (one per room).</summary>
    private void TrackVoice()
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        Recorder? rec = ns != null ? ns.localRecorder : null;
        LocalVoice? voice = rec != null ? rec.Voice : null;
        if (ReferenceEquals(voice, _tappedVoice))
            return;
        _tappedVoice = voice;
        _tap = null;
        if (voice == null)
            return;
        try
        {
            _tap = VoiceTap.Attach(voice);
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.Attach", ex);
        }
    }

    private void PollButton()
    {
        bool enabled = Settings.JarvisEnabled != null && Settings.JarvisEnabled.Value;
        int binding = Settings.JarvisButton != null ? Settings.JarvisButton.Value : 0;
        bool held = enabled && binding != 0 && !ButtonConflict && HandInput.BindingHeld(binding);
        if (held && !_prevHeld)
            OnPress(binding);
        else if (!held && _prevHeld)
            OnRelease();
        _prevHeld = held;
    }

    private void OnPress(int binding)
    {
        Log.Info("[Jarvis] button pressed (" + HandInput.BindingName(binding) + "), state " + State);
        if (State == Phase.Listening && _toggleMode)
        {
            StopListening();
            return;
        }
        _pressedAt = Time.unscaledTime;
        StartListening(binding == 1 || binding == 3);
    }

    private void OnRelease()
    {
        if (State != Phase.Listening || _toggleMode)
            return;
        if (Time.unscaledTime - _pressedAt < TapSeconds)
            _toggleMode = true;   // a tap: keep listening until the next press
        else
            StopListening();
    }

    private void StartListening(bool leftHand)
    {
        CancelAll();
        if (!CheckConfigured())
            return;

        _toggleMode = false;
        _listenStart = Time.unscaledTime;
        if (_tap != null && _tap.Flowing)
        {
            _tap.StartCapture(MaxListenSeconds);
            _unityMic = false;
        }
        else if (Recording.LocalMic.Instance != null && Recording.LocalMic.Instance.StartCapture(MaxListenSeconds))
        {
            // Outside a room, or the game has you muted: Twisty's own mic (the one the camera records from).
            _unityMic = true;
        }
        else
        {
            Fail("Can't open your microphone. Is another app using it?");
            return;
        }

        State = Phase.Listening;
        Caption().Show("LISTENING...", JarvisCaption.Tone.Listening, 0f);
        HandInput.Haptic(leftHand, 0.3f, 0.05f);
    }

    private void TickListening()
    {
        bool full = Time.unscaledTime - _listenStart >= MaxListenSeconds;
        bool lostVoice = _unityMic
            ? Recording.LocalMic.Instance == null || !Recording.LocalMic.Instance.Running
            : _tap == null || !_tap.Flowing;
        if (full || lostVoice)
            StopListening();
    }

    private void StopListening()
    {
        float[]? samples = null;
        int rate = 0, channels = 1, count = 0;
        if (_unityMic)
        {
            Recording.LocalMic? mic = Recording.LocalMic.Instance;
            if (mic != null)
                samples = mic.StopCapture(out rate, out channels, out count);
            _unityMic = false;
        }
        else if (_tap != null)
        {
            samples = _tap.StopCapture(out rate, out channels, out count);
        }

        if (samples == null || rate <= 0 || count < rate * channels * MinSpeechSeconds)
        {
            Fail("Didn't catch that.");
            return;
        }

        byte[] wav = WavAudio.Encode16(samples, count, rate, channels);
        TakeView();
        StartCoroutine(Pipeline(wav, null, _request));
    }

    // ------------------------------------------------------------------ pipeline

    private sealed class Result
    {
        public string? Text;
        public string? Error;
    }

    private IEnumerator Pipeline(byte[]? wav, string? typed, int id)
    {
        int lobby = _lobby;
        string? heard = typed;
        if (wav != null)
        {
            State = Phase.Transcribing;
            Caption().Show("...", JarvisCaption.Tone.Dim, 0f);
            var stt = new Result();
            yield return Transcribe(wav, stt);
            if (id != _request)
                yield break;
            if (stt.Error != null)
            {
                Fail(stt.Error);
                yield break;
            }
            heard = stt.Text;
        }
        if (string.IsNullOrWhiteSpace(heard))
        {
            Fail("Didn't catch that.");
            yield break;
        }

        LastHeard = heard!.Trim();
        State = Phase.Thinking;
        Caption().Show("\"" + LastHeard + "\"", JarvisCaption.Tone.Dim, 0f);
        var chat = new Result();
        yield return Chat(LastHeard, chat);
        if (id != _request)
            yield break;
        if (chat.Error != null)
        {
            Fail(chat.Error);
            yield break;
        }

        string answer = chat.Text!;
        LastAnswer = answer;
        if (lobby == _lobby)
        {
            Remember("user", LastHeard);
            Remember("assistant", answer);
        }
        Caption().Show(answer, JarvisCaption.Tone.Normal, 0f);

        // Still Thinking while the voice downloads: Speaking starts with playback, so Update can tell when it ends.
        byte[]? audio = null;
        string? ttsError = null;
        yield return Speech(answer, bytes => audio = bytes, err => ttsError = err);
        if (id != _request)
            yield break;
        if (audio == null)
        {
            LastAnswer = answer + "  (no voice: " + ttsError + ")";
            Caption().Show(answer, JarvisCaption.Tone.Normal, 6f);
            State = Phase.Idle;
            yield break;
        }
        Play(audio, answer);
    }

    private void Play(byte[] wav, string answer)
    {
        float[]? samples = WavAudio.Decode(wav, out int rate, out int channels, out string? error);
        if (samples == null || samples.Length == 0)
        {
            LastAnswer = answer + "  (no voice: " + (error ?? "empty audio") + ")";
            Caption().Show(answer, JarvisCaption.Tone.Normal, 6f);
            State = Phase.Idle;
            return;
        }

        ReleaseSpeech();
        // Filled through the reader callback: AudioClip.SetData has Span overloads this project's references can't see.
        int read = 0;
        _speech = AudioClip.Create("Jarvis", samples.Length / channels, channels, rate, false, data =>
        {
            int n = Math.Min(data.Length, samples.Length - read);
            if (n > 0)
                Array.Copy(samples, read, data, 0, n);
            for (int i = Math.Max(n, 0); i < data.Length; i++)
                data[i] = 0f;
            read += Math.Max(n, 0);
        });
        _source.clip = _speech;
        _source.volume = Settings.JarvisVolume != null ? Mathf.Clamp01(Settings.JarvisVolume.Value) : 1f;
        _source.Play();
        State = Phase.Speaking;

        if (Settings.JarvisSpeakInMic != null && Settings.JarvisSpeakInMic.Value)
        {
            if (_tap != null && _tap.Flowing)
                _tap.Inject(WavAudio.ToMono(samples, channels), rate);
            else
                LastAnswer = answer + "  (only you heard it: no voice chat outside a room)";
        }
    }

    private void FinishSpeaking()
    {
        State = Phase.Idle;
        _caption?.HideAfter(4f);
        ReleaseSpeech();
    }

    /// <summary>Each lobby starts a fresh conversation: joining a room (a new one, or the same code again) forgets the last.</summary>
    private void TrackRoom()
    {
        string room = PlayerTracker.Instance != null ? PlayerTracker.Instance.RoomCode : "";
        if (string.Equals(room, _room, StringComparison.Ordinal))
            return;
        _room = room;
        if (room.Length == 0)
            return;
        _lobby++;
        _history.Clear();
    }

    private void Remember(string role, string text)
    {
        _history.Add(new KeyValuePair<string, string>(role, text));
        while (_history.Count > MaxHistory)
            _history.RemoveAt(0);
    }

    // ------------------------------------------------------------------ HTTP

    private static string AudioBase()
    {
        string own = Settings.JarvisUrl != null ? Settings.JarvisUrl.Value : "";
        return AiClient.BaseUrl(string.IsNullOrWhiteSpace(own) ? Settings.AiUrl.Value : own);
    }

    private static string AudioKey()
    {
        string own = Settings.JarvisApiKey != null ? Settings.JarvisApiKey.Value.Trim() : "";
        return own.Length > 0 ? own : Settings.AiApiKey != null ? Settings.AiApiKey.Value.Trim() : "";
    }

    private static void Authorize(UnityWebRequest req, string key)
    {
        if (key.Length > 0)
            req.SetRequestHeader("Authorization", "Bearer " + key);
    }

    /// <summary>
    /// Speech to text: the speech service, then Windows' offline recognizer if that fails (or only Windows, with
    /// <c>SpeechProvider = windows</c>).
    /// </summary>
    private static IEnumerator Transcribe(byte[] wav, Result result)
    {
        bool windowsOnly = SpeechProviderName == "windows";
        if (!windowsOnly)
        {
            yield return CloudTranscribe(wav, result);
            if (result.Error == null || !WindowsSpeech.Available)
                yield break;
            Log.Warn("[Jarvis] " + result.Error + " Trying Windows speech recognition.");
        }
        else if (!WindowsSpeech.Available)
        {
            result.Error = "Windows speech isn't available here (it needs Windows, not Wine).";
            yield break;
        }
        WindowsSpeech.Job job = WindowsSpeech.Recognize(wav, Language());
        while (!job.Done)
            yield return null;
        if (job.Error != null)
        {
            result.Error = result.Error != null ? result.Error + " Windows speech: " + job.Error : job.Error;
            yield break;
        }
        result.Error = null;
        result.Text = job.Text ?? "";
    }

    private static IEnumerator CloudTranscribe(byte[] wav, Result result)
    {
        bool nvidia = UseNvidiaSpeech;
        var form = new List<IMultipartFormSection>
        {
            new MultipartFormFileSection("file", wav, "speech.wav", "audio/wav"),
            nvidia
                ? new MultipartFormDataSection("language", Language())
                : new MultipartFormDataSection("model", Settings.JarvisSttModel != null ? Settings.JarvisSttModel.Value.Trim() : "whisper-1"),
        };
        UnityWebRequest req;
        try
        {
            req = UnityWebRequest.Post(nvidia ? Settings.JarvisNvidiaSttUrl.Value.Trim() : AudioBase() + "/audio/transcriptions", form);
            req.timeout = TimeoutSeconds;
            if (nvidia)
                NvidiaWait(req);
            Authorize(req, AudioKey());
        }
        catch (Exception ex)
        {
            result.Error = "Bad Jarvis URL: " + ex.Message;
            yield break;
        }

        using (req)
        {
            yield return req.SendWebRequest();
            string body = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
            if (req.result != UnityWebRequest.Result.Success)
            {
                result.Error = Failure("Speech-to-text", req, body);
                yield break;
            }
            if (req.responseCode == 202)
            {
                result.Error = "NVIDIA's speech service is busy (still queued).";
                yield break;
            }
            try
            {
                result.Text = ((string?)JObject.Parse(body)["text"] ?? "").Trim();
            }
            catch (Exception ex)
            {
                result.Error = "Couldn't read the transcript: " + ex.Message;
            }
        }
    }

    /// <summary>
    /// Asks the AI, letting it call tools (colour, name, cosmetics, web search) for up to <see cref="MaxToolRounds"/>
    /// rounds before it must answer. Endpoints or models without tool support are retried once without tools.
    /// </summary>
    private IEnumerator Chat(string question, Result result)
    {
        if (ClaudeCode.Selected)
        {
            yield return ChatClaude(question, result);
            yield break;
        }
        JArray tools = Tools();
        bool useTools = tools.Count > 0;
        string system = !useTools ? SystemPrompt : SystemPrompt + ToolPrompt + (VisionOn ? SightPrompt : "");
        var messages = new JArray
        {
            new JObject { ["role"] = "system", ["content"] = system },
            new JObject { ["role"] = "system", ["content"] = LobbyContext() },
        };
        foreach (KeyValuePair<string, string> m in _history)
            messages.Add(new JObject { ["role"] = m.Key, ["content"] = m.Value });
        messages.Add(new JObject { ["role"] = "user", ["content"] = question });
        string key = Settings.AiApiKey != null ? Settings.AiApiKey.Value.Trim() : "";

        for (int round = 0; round <= MaxToolRounds; round++)
        {
            var body = new JObject
            {
                ["model"] = Settings.AiModel != null ? Settings.AiModel.Value.Trim() : "",
                ["max_tokens"] = 500,   // room for reasoning models, which think before they answer
                ["temperature"] = 0.6,
                ["messages"] = messages,
            };
            // The last round gets no tools, so the model has to answer.
            if (useTools && round < MaxToolRounds)
                body["tools"] = tools;

            UnityWebRequest req;
            try
            {
                req = JsonPost(AiClient.ChatEndpoint(), body, key);
            }
            catch (Exception ex)
            {
                result.Error = "Bad AI URL: " + ex.Message;
                yield break;
            }

            JObject? message = null;
            using (req)
            {
                yield return req.SendWebRequest();
                string text = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
                if (req.result != UnityWebRequest.Result.Success)
                {
                    if (useTools && round == 0 && text.IndexOf("tool", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        useTools = false;   // this model or server has no tool calls: ask again without them
                        messages[0]["content"] = SystemPrompt;
                        round--;
                        continue;
                    }
                    result.Error = Failure("AI", req, text);
                    yield break;
                }
                try
                {
                    message = JObject.Parse(text)["choices"]?[0]?["message"] as JObject;
                }
                catch (Exception ex)
                {
                    result.Error = "Couldn't read the AI answer: " + ex.Message;
                    yield break;
                }
            }
            if (message == null)
            {
                result.Error = "The AI returned no answer.";
                yield break;
            }

            if (message["tool_calls"] is JArray calls && calls.Count > 0 && useTools)
            {
                messages.Add(message.DeepClone());
                foreach (JToken call in calls)
                {
                    string id = (string?)call["id"] ?? "";
                    string name = (string?)call["function"]?["name"] ?? "";
                    JObject args;
                    try
                    {
                        args = JObject.Parse((string?)call["function"]?["arguments"] ?? "{}");
                    }
                    catch (Exception)
                    {
                        args = new JObject();
                    }
                    string output = "";
                    yield return RunTool(name, args, s => output = s);
                    messages.Add(new JObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = output });
                }
                continue;
            }

            string content = AiClient.StripThinking((string?)message["content"] ?? "");
            if (content.Length == 0)
                result.Error = "The AI returned an empty answer.";
            else
                result.Text = content;
            yield break;
        }
        result.Error = "Jarvis got stuck using its tools.";
    }

    /// <summary>
    /// <see cref="Chat"/> through Claude Code. It runs once per round with no tools of its own, so Jarvis's tools are
    /// listed in the system prompt and the reply follows a JSON schema: say something, or call one tool. Tool results
    /// go into the next round's prompt; the last round has no schema, so it has to answer.
    /// </summary>
    private IEnumerator ChatClaude(string question, Result result)
    {
        JArray tools = Tools();
        var sb = new StringBuilder(2048);
        sb.AppendLine(LobbyContext());
        if (_history.Count > 0)
        {
            sb.AppendLine("Conversation so far:");
            foreach (KeyValuePair<string, string> m in _history)
                sb.Append(m.Key == "user" ? "Player: " : "Jarvis: ").AppendLine(m.Value);
            sb.AppendLine();
        }
        sb.Append("Player: ").AppendLine(question);
        string conversation = sb.ToString();
        var toolLog = new StringBuilder();

        for (int round = 0; round <= MaxToolRounds; round++)
        {
            bool offer = tools.Count > 0 && round < MaxToolRounds;
            string system = SystemPrompt + (tools.Count > 0 ? ToolPrompt + (VisionOn ? SightPrompt : "") : "")
                + (offer ? ClaudeToolGuide(tools) : "");
            string prompt = conversation
                + (toolLog.Length > 0 ? "\nYour tool calls so far and what they returned:\n" + toolLog : "")
                + (offer ? "" : "\nAnswer the player now.");
            ClaudeCode.Job job = ClaudeCode.Ask(system, prompt, null, offer ? ClaudeSchema(tools) : null);
            yield return ClaudeCode.Wait(job);
            if (job.Error != null)
            {
                result.Error = job.Error;
                yield break;
            }

            JObject? reply = job.Structured;
            if (reply == null && offer && (job.Text ?? "").StartsWith("{", StringComparison.Ordinal))
            {
                try
                {
                    reply = JObject.Parse(job.Text!);
                }
                catch (Newtonsoft.Json.JsonException)
                {
                    // Plain text after all.
                }
            }
            if (offer && reply != null && (string?)reply["action"] == "tool")
            {
                string name = (string?)reply["tool"] ?? "";
                JObject args = reply["args"] as JObject ?? new JObject();
                string output = "";
                yield return RunTool(name, args, s => output = s);
                toolLog.Append("- ").Append(name).Append(' ').Append(args.ToString(Newtonsoft.Json.Formatting.None))
                    .Append(" returned: ").AppendLine(output);
                continue;
            }

            string content = AiClient.StripThinking(reply != null ? (string?)reply["say"] ?? "" : job.Text ?? "");
            if (content.Length == 0)
                result.Error = "The AI returned an empty answer.";
            else
                result.Text = content;
            yield break;
        }
        result.Error = "Jarvis got stuck using its tools.";
    }

    /// <summary>Jarvis's tools as text for Claude Code's system prompt, with how to call one.</summary>
    private static string ClaudeToolGuide(JArray tools)
    {
        var sb = new StringBuilder("\n\nYour tools:\n");
        foreach (JToken tool in tools)
        {
            JToken? f = tool["function"];
            sb.Append("- ").Append((string?)f?["name"]).Append('(');
            int n = 0;
            if (f?["parameters"]?["properties"] is JObject props)
            {
                foreach (JProperty p in props.Properties())
                {
                    sb.Append(n++ == 0 ? "" : ", ").Append(p.Name).Append(": ").Append((string?)p.Value["type"])
                      .Append(" - ").Append((string?)p.Value["description"]);
                }
            }
            sb.Append("): ").AppendLine((string?)f?["description"]);
        }
        sb.Append("Reply in JSON. To use a tool, set action to \"tool\", tool to its name and args to its arguments; "
            + "you then get what it returned and can use another or answer. To answer, set action to \"say\" and put "
            + "what Jarvis says out loud in say.");
        return sb.ToString();
    }

    /// <summary>The reply schema for a Claude Code round that may call a tool.</summary>
    private static JObject ClaudeSchema(JArray tools)
    {
        var names = new JArray();
        foreach (JToken tool in tools)
            names.Add((string?)tool["function"]?["name"] ?? "");
        return new JObject
        {
            ["type"] = "object",
            ["properties"] = new JObject
            {
                ["action"] = new JObject { ["type"] = "string", ["enum"] = new JArray("say", "tool") },
                ["say"] = new JObject { ["type"] = "string", ["description"] = "What Jarvis says out loud, when action is say." },
                ["tool"] = new JObject { ["type"] = "string", ["enum"] = names },
                ["args"] = new JObject { ["type"] = "object", ["description"] = "The tool's arguments, when action is tool." },
            },
            ["required"] = new JArray("action"),
        };
    }

    // ------------------------------------------------------------------ tools

    private static JArray Tools()
    {
        var tools = new JArray();
        if (Settings.JarvisActions != null && Settings.JarvisActions.Value)
        {
            tools.Add(Tool("set_color", "Change the player's own Gorilla Tag colour. Each channel is 0-9, like the game's computer.",
                new JObject
                {
                    ["red"] = IntParam("Red, 0-9"),
                    ["green"] = IntParam("Green, 0-9"),
                    ["blue"] = IntParam("Blue, 0-9"),
                }, "red", "green", "blue"));
            tools.Add(Tool("set_name", "Change the player's own name. Letters and digits only, at most 12 characters. "
                + "The game checks it on its server and may refuse it.",
                new JObject { ["name"] = StringParam("The new name") }, "name"));
            tools.Add(Tool("list_my_cosmetics", "List what the player is wearing and the cosmetics they own, optionally filtered by words in the name.",
                new JObject { ["query"] = StringParam("Optional words to filter by, e.g. 'hat' or 'banana'") }));
            tools.Add(Tool("equip_cosmetic", "Put on a cosmetic the player owns, by name.",
                new JObject
                {
                    ["name"] = StringParam("The cosmetic's name, or words from it"),
                    ["left_hand"] = new JObject { ["type"] = "boolean", ["description"] = "For held items: true for the left hand. Default false." },
                }, "name"));
            tools.Add(Tool("unequip_cosmetic", "Take off a cosmetic the player is wearing, by name.",
                new JObject { ["name"] = StringParam("The cosmetic's name, or words from it") }, "name"));
        }
        if (Settings.JarvisWebSearch != null && Settings.JarvisWebSearch.Value)
        {
            tools.Add(Tool("web_search", "Search the web for current or factual information.",
                new JObject { ["query"] = StringParam("What to search for") }, "query"));
        }
        if (VisionOn)
        {
            tools.Add(Tool("look", "See what the player sees in their headset (a picture of their view, with name tags). Use it "
                + "whenever the question is about what they are looking at, who is in front of them, what something looks "
                + "like or says, or anything else visual.",
                new JObject { ["question"] = StringParam("What to find out from the picture") }, "question"));
        }
        return tools;
    }

    private static JObject Tool(string name, string description, JObject properties, params string[] required) => new()
    {
        ["type"] = "function",
        ["function"] = new JObject
        {
            ["name"] = name,
            ["description"] = description,
            ["parameters"] = new JObject
            {
                ["type"] = "object",
                ["properties"] = properties,
                ["required"] = new JArray(required),
            },
        },
    };

    private static JObject StringParam(string description) => new() { ["type"] = "string", ["description"] = description };

    private static JObject IntParam(string description) => new()
    {
        ["type"] = "integer",
        ["minimum"] = 0,
        ["maximum"] = 9,
        ["description"] = description,
    };

    private IEnumerator RunTool(string name, JObject args, Action<string> done)
    {
        bool actions = Settings.JarvisActions != null && Settings.JarvisActions.Value;
        bool search = Settings.JarvisWebSearch != null && Settings.JarvisWebSearch.Value;
        string Text(string k) => ((string?)args[k] ?? "").Trim();
        int Int(string k) => args[k] != null
            && double.TryParse(args[k]!.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? (int)Math.Round(v) : 0;
        bool Flag(string k) => args[k] != null && args[k]!.Type == JTokenType.Boolean && (bool)args[k]!;
        void Say(string caption) => Caption().Show(caption, JarvisCaption.Tone.Dim, 0f);

        string output = "";
        string? failure = null;
        void Result(string s) => output = s;
        IEnumerator? slow = null;
        try
        {
            switch (name)
            {
                case "set_color" when actions:
                    Say("Changing your colour...");
                    output = JarvisActions.SetColor(Int("red"), Int("green"), Int("blue"));
                    break;
                case "set_name" when actions:
                    Say("Changing your name...");
                    slow = JarvisActions.SetName(Text("name"), Result);
                    break;
                case "list_my_cosmetics" when actions:
                    output = JarvisActions.ListCosmetics(Text("query"));
                    break;
                case "equip_cosmetic" when actions:
                    Say("Putting on " + Text("name") + "...");
                    slow = JarvisActions.Equip(Text("name"), Flag("left_hand"), Result);
                    break;
                case "unequip_cosmetic" when actions:
                    Say("Taking off " + Text("name") + "...");
                    slow = JarvisActions.Unequip(Text("name"), Result);
                    break;
                case "web_search" when search:
                    Say("Searching: " + Text("query"));
                    slow = WebSearch.Search(Text("query"), Result);
                    break;
                case "look" when VisionOn:
                    Say("Looking...");
                    slow = Look(Text("question"), Result);
                    break;
                default:
                    output = "Unknown or disabled tool: " + name;
                    break;
            }
        }
        catch (Exception ex)
        {
            failure = ex.ToString();
        }
        if (slow != null)
            yield return Guarded(slow, ex => failure = ex.ToString());

        if (failure != null)
        {
            Log.Warn("[Jarvis] tool " + name + " failed: " + failure);
            output = "That failed inside the game.";
        }
        Log.Info("[Jarvis] " + name + " " + args.ToString(Newtonsoft.Json.Formatting.None) + " -> "
            + (output.Length > 200 ? output.Substring(0, 200) + "..." : output));
        done(output);
    }

    /// <summary>
    /// Runs a coroutine (and the ones it yields) so that an exception is reported instead of silently ending the whole
    /// chain, which would leave Jarvis stuck on its last caption.
    /// </summary>
    private static IEnumerator Guarded(IEnumerator inner, Action<Exception> failed)
    {
        while (true)
        {
            object? current;
            try
            {
                if (!inner.MoveNext())
                    yield break;
                current = inner.Current;
            }
            catch (Exception ex)
            {
                failed(ex);
                yield break;
            }
            yield return current is IEnumerator nested ? Guarded(nested, failed) : current;
        }
    }

    // ------------------------------------------------------------------ vision

    private static bool VisionOn => Settings.JarvisVision != null && Settings.JarvisVision.Value;

    /// <summary>The model that looks at pictures: the setting, else NVIDIA's omni model on NVIDIA, else the AI model.</summary>
    internal static string VisionModel
    {
        get
        {
            string own = (Settings.JarvisVisionModel?.Value ?? "").Trim();
            if (own.Length > 0)
                return own;
            return IsNvidiaUrl(Settings.AiUrl.Value) ? NvidiaVisionModel : Settings.AiModel.Value.Trim();
        }
    }

    /// <summary>Takes the picture as the question is asked, so it shows what the player was looking at then.</summary>
    private void TakeView()
    {
        _view ??= new ViewCapture(hidden => Caption().SetHidden(hidden));
        _shot = VisionOn ? _view.Take() : null;
    }

    /// <summary>Sends the picture to the vision model with the question and returns what it says.</summary>
    private IEnumerator Look(string question, Action<string> done)
    {
        if (_shot == null)
            TakeView();
        ViewCapture.Shot? shot = _shot;
        if (shot == null)
        {
            done("Vision is turned off.");
            yield break;
        }
        float until = Time.unscaledTime + ViewCapture.TimeoutSeconds;
        while (!shot.Done && Time.unscaledTime < until)
            yield return null;
        if (shot.Jpeg == null)
        {
            done("Couldn't take a picture of the view: " + (shot.Error ?? "it timed out"));
            yield break;
        }
        SaveView(shot.Jpeg);

        if (ClaudeCode.Selected)
        {
            ClaudeCode.Job job = ClaudeCode.Ask(VisionPrompt, question.Length > 0 ? question : "What do you see?", shot.Jpeg);
            yield return ClaudeCode.Wait(job);
            string seen = AiClient.StripThinking(job.Text ?? "");
            done(job.Error != null ? "Looking failed: " + job.Error
                : seen.Length > 0 ? "The picture of the player's view shows: " + seen : "Claude returned nothing for the picture.");
            yield break;
        }

        var body = new JObject
        {
            ["model"] = VisionModel,
            ["max_tokens"] = 350,
            ["temperature"] = 0.2,
            ["messages"] = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = VisionPrompt },
                new JObject
                {
                    ["role"] = "user",
                    ["content"] = new JArray
                    {
                        new JObject { ["type"] = "text", ["text"] = question.Length > 0 ? question : "What do you see?" },
                        new JObject
                        {
                            ["type"] = "image_url",
                            ["image_url"] = new JObject { ["url"] = "data:image/jpeg;base64," + Convert.ToBase64String(shot.Jpeg) },
                        },
                    },
                },
            },
        };
        // NVIDIA's omni model otherwise spends the whole answer on hidden reasoning.
        if (IsNvidiaUrl(Settings.AiUrl.Value))
            body["chat_template_kwargs"] = new JObject { ["enable_thinking"] = false };

        using UnityWebRequest req = JsonPost(AiClient.ChatEndpoint(), body, Settings.AiApiKey != null ? Settings.AiApiKey.Value.Trim() : "");
        yield return req.SendWebRequest();
        string text = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
        if (req.result != UnityWebRequest.Result.Success)
        {
            done(Failure("Looking with " + VisionModel, req, text));
            yield break;
        }
        string content = AiClient.StripThinking((string?)JObject.Parse(text)["choices"]?[0]?["message"]?["content"] ?? "");
        done(content.Length > 0 ? "The picture of the player's view shows: " + content : "The vision model returned nothing.");
    }

    /// <summary>Keeps the last picture sent, so the player can check what Jarvis saw.</summary>
    private static void SaveView(byte[] jpeg)
    {
        try
        {
            string dir = Path.Combine(Paths.CachePath, "Twisty");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "jarvis-view.jpg"), jpeg);
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.SaveView", ex);
        }
    }

    /// <summary>Text to speech: the speech service, then a Windows voice if that fails (or only Windows).</summary>
    private static IEnumerator Speech(string text, Action<byte[]> done, Action<string> failed)
    {
        bool windowsOnly = SpeechProviderName == "windows";
        string? cloudError = null;
        if (!windowsOnly)
        {
            byte[]? audio = null;
            yield return CloudSpeech(text, bytes => audio = bytes, err => cloudError = err);
            if (audio != null)
            {
                done(audio);
                yield break;
            }
            if (!WindowsSpeech.Available)
            {
                failed(cloudError ?? "no audio");
                yield break;
            }
            Log.Warn("[Jarvis] voice failed (" + cloudError + "). Using a Windows voice.");
        }
        else if (!WindowsSpeech.Available)
        {
            failed("Windows speech isn't available here");
            yield break;
        }
        WindowsSpeech.Job job = WindowsSpeech.Speak(text, Language());
        while (!job.Done)
            yield return null;
        if (job.Audio != null)
            done(job.Audio);
        else
            failed(cloudError != null ? cloudError + "; Windows: " + job.Error : job.Error ?? "no audio");
    }

    private static string SpeechProviderName => (Settings.JarvisSpeechProvider?.Value ?? "auto").Trim().ToLowerInvariant();

    /// <summary>
    /// NVIDIA's hosted functions hold a request open while it waits in their queue; ask for an answer (or a 202
    /// "still queued") within 15 s, so an outage there turns into the Windows fallback quickly instead of a long hang.
    /// </summary>
    private static void NvidiaWait(UnityWebRequest req)
    {
        req.SetRequestHeader("NVCF-POLL-SECONDS", "15");
        req.timeout = 20;
    }

    private static IEnumerator CloudSpeech(string text, Action<byte[]> done, Action<string> failed)
    {
        if (text.Length > MaxSpokenChars)
            text = text.Substring(0, MaxSpokenChars);
        if (UseNvidiaSpeech)
        {
            yield return NvidiaSpeech(text, done, failed);
            yield break;
        }
        string model = Settings.JarvisTtsModel != null ? Settings.JarvisTtsModel.Value.Trim() : "tts-1";
        var body = new JObject
        {
            ["model"] = model,
            ["input"] = text,
            ["voice"] = Settings.JarvisVoice != null ? Settings.JarvisVoice.Value.Trim() : "fable",
            ["response_format"] = "wav",
        };
        if (model.StartsWith("gpt-4o", StringComparison.OrdinalIgnoreCase))
            body["instructions"] = TtsInstructions;

        UnityWebRequest req;
        try
        {
            req = JsonPost(AudioBase() + "/audio/speech", body, AudioKey());
        }
        catch (Exception ex)
        {
            failed("bad URL: " + ex.Message);
            yield break;
        }

        using (req)
        {
            yield return req.SendWebRequest();
            byte[]? data = req.downloadHandler != null ? req.downloadHandler.data : null;
            if (req.result != UnityWebRequest.Result.Success || data == null || data.Length == 0)
            {
                string err = data != null && data.Length > 0 ? Encoding.UTF8.GetString(data) : "";
                failed(Failure("text-to-speech", req, err));
                yield break;
            }
            done(data);
        }
    }

    /// <summary>
    /// NVIDIA's Magpie text-to-speech (build.nvidia.com): multipart form fields, WAV back. Not the OpenAI format,
    /// but the same API key as NVIDIA's chat models.
    /// </summary>
    private static IEnumerator NvidiaSpeech(string text, Action<byte[]> done, Action<string> failed)
    {
        var form = new List<IMultipartFormSection>
        {
            new MultipartFormDataSection("text", text),
            new MultipartFormDataSection("language", Language()),
            new MultipartFormDataSection("voice", (Settings.JarvisNvidiaVoice?.Value ?? "").Trim()),
            new MultipartFormDataSection("encoding", "LINEAR_PCM"),
            new MultipartFormDataSection("sample_rate_hz", "44100"),
        };
        UnityWebRequest req;
        try
        {
            req = UnityWebRequest.Post(Settings.JarvisNvidiaTtsUrl.Value.Trim(), form);
            req.timeout = TimeoutSeconds;
            NvidiaWait(req);
            Authorize(req, AudioKey());
        }
        catch (Exception ex)
        {
            failed("bad URL: " + ex.Message);
            yield break;
        }

        using (req)
        {
            yield return req.SendWebRequest();
            byte[]? data = req.downloadHandler != null ? req.downloadHandler.data : null;
            if (req.result != UnityWebRequest.Result.Success || data == null || data.Length == 0)
            {
                string err = data != null && data.Length > 0 ? Encoding.UTF8.GetString(data) : "";
                failed(Failure("text-to-speech", req, err));
                yield break;
            }
            done(data);
        }
    }

    /// <summary>
    /// True when speech goes to NVIDIA's own speech models: SpeechProvider says so, or it is "auto" and the speech
    /// URL (or, without one, the AI URL) is an nvidia.com address, as for NVIDIA NIM chat users.
    /// </summary>
    internal static bool UseNvidiaSpeech
    {
        get
        {
            string p = (Settings.JarvisSpeechProvider?.Value ?? "auto").Trim().ToLowerInvariant();
            if (p == "nvidia")
                return true;
            if (p == "openai")
                return false;
            string own = Settings.JarvisUrl != null ? Settings.JarvisUrl.Value : "";
            string url = string.IsNullOrWhiteSpace(own) ? Settings.AiUrl.Value : own;
            return IsNvidiaUrl(url);
        }
    }

    private static bool IsNvidiaUrl(string url) => url.IndexOf("nvidia.com", StringComparison.OrdinalIgnoreCase) >= 0;

    private static string Language()
    {
        string l = (Settings.JarvisLanguage?.Value ?? "").Trim();
        return l.Length > 0 ? l : "en-US";
    }

    private static UnityWebRequest JsonPost(string url, JObject body, string key)
    {
        byte[] payload = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));
        var req = new UnityWebRequest(url, "POST")
        {
            uploadHandler = new UploadHandlerRaw(payload),
            downloadHandler = new DownloadHandlerBuffer(),
            timeout = TimeoutSeconds,
        };
        req.SetRequestHeader("Content-Type", "application/json");
        Authorize(req, key);
        return req;
    }

    private static string Failure(string what, UnityWebRequest req, string body)
    {
        string detail = AiClient.ErrorMessage(body);
        return what + " failed (" + (req.responseCode > 0 ? "HTTP " + req.responseCode.ToString(CultureInfo.InvariantCulture) : req.error) + ")"
            + (detail.Length > 0 ? ": " + detail : ".");
    }

    /// <summary>Who is in the room, for questions about the lobby. Names, platforms, FPS and flag names only.</summary>
    private static string LobbyContext()
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder(1024);
        sb.Append("Local time: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm", inv)).AppendLine(".");
        try
        {
            sb.AppendLine(JarvisActions.Describe());
        }
        catch (Exception ex)
        {
            Log.Once("Jarvis.Describe", ex);
        }
        NetworkSystem? ns = NetworkSystem.Instance;
        PlayerTracker? tracker = PlayerTracker.Instance;
        if (ns == null || !ns.InRoom || tracker == null)
        {
            sb.Append("The player is not in a room.");
            return sb.ToString();
        }
        IReadOnlyList<PlayerInfo> players = tracker.Players;
        sb.Append("The player is in a room with ").Append(players.Count.ToString(inv)).AppendLine(" other players:");
        foreach (PlayerInfo p in players)
        {
            sb.Append("- ").Append(p.DisplayName).Append(" (").Append(p.Platform.Short);
            if (p.HasPacket)
                sb.Append(", ").Append(p.Fps.ToString(inv)).Append(" FPS");
            sb.Append("): ");
            int n = 0;
            for (int i = 0; i < SuspicionInfo.All.Length; i++)
            {
                Suspicion flag = SuspicionInfo.All[i];
                if (!p.HasFlag(flag))
                    continue;
                sb.Append(n++ == 0 ? "" : ", ").Append(SuspicionInfo.Label(flag)).Append(" [").Append(SuspicionInfo.SeverityOf(flag)).Append(']');
            }
            sb.AppendLine(n == 0 ? "no flags" : "");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ helpers

    private bool CheckConfigured()
    {
        if (AiClient.Configured)
            return true;
        Fail("Set up AI first: desktop window (F2), AI tab.");
        return false;
    }

    private void Fail(string message)
    {
        Log.Warn("[Jarvis] " + message);
        State = Phase.Idle;
        LastAnswer = message;
        Caption().Show(message, JarvisCaption.Tone.Warn, 4f);
    }

    /// <summary>Stops listening, speaking and any request in flight.</summary>
    private void CancelAll()
    {
        _request++;
        StopAllCoroutines();
        if (_unityMic)
        {
            Recording.LocalMic.Instance?.StopCapture(out _, out _, out _);
            _unityMic = false;
        }
        _tap?.StopCapture(out _, out _, out _);
        _tap?.StopInject();
        if (_source.isPlaying)
            _source.Stop();
        ReleaseSpeech();
        State = Phase.Idle;
    }

    private void ReleaseSpeech()
    {
        if (_speech == null)
            return;
        if (_source.clip == _speech)
            _source.clip = null;
        Destroy(_speech);
        _speech = null;
    }

    private JarvisCaption Caption() => _caption ??= new JarvisCaption();
}
