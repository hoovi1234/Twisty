using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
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
/// <see cref="Settings.JarvisSpeakInMic"/> also plays it into the game's voice chat.
/// <para>
/// The microphone is read through a <see cref="VoiceTap"/> on the game's own voice stream, so it is never opened
/// twice. Outside a room (no voice stream) Unity's microphone is used directly. Requests run as coroutines on the
/// main thread; a new press cancels whatever is in flight.
/// </para>
/// <para>Sent data: the recorded speech (only while the button is held), the transcript, the last few exchanges and
/// players' display names, platforms, FPS and flag names. Not sent: user IDs, the room code.</para>
/// </summary>
public sealed class JarvisController : MonoBehaviour
{
    internal enum Phase { Idle, Listening, Transcribing, Thinking, Speaking }

    public static JarvisController? Instance { get; private set; }

    private const int MaxListenSeconds = 20;
    private const float TapSeconds = 0.35f;
    private const float MinSpeechSeconds = 0.3f;
    private const int UnityMicRate = 16000;
    private const int TimeoutSeconds = 45;
    private const int MaxHistory = 6;
    private const int MaxSpokenChars = 600;

    private const string SystemPrompt =
        "You are Jarvis, a voice assistant built into Twisty, a client-side Gorilla Tag mod that checks other players "
        + "for cheating. The player hears you through their headset, so answer in one to three short spoken sentences: "
        + "plain words, no lists, no markdown, no emojis, no links. Be calm, polite and a little dry-witted. You cannot "
        + "control the game or the mod; when asked to do something, say how the player can do it. Use the lobby "
        + "information when a question is about the players. The mod's flags are signals, not proof.";

    private const string TtsInstructions = "Speak as Jarvis: a calm, polite, slightly dry-witted British AI butler, at a brisk pace.";

    internal Phase State { get; private set; }
    /// <summary>What Jarvis last heard (the transcript), for the desktop window.</summary>
    internal string LastHeard { get; private set; } = "";
    /// <summary>Jarvis's last answer, or the last problem.</summary>
    internal string LastAnswer { get; private set; } = "";

    private readonly List<KeyValuePair<string, string>> _history = new();
    private bool _prevHeld;
    private float _pressedAt;
    private bool _toggleMode;
    private float _listenStart;
    private int _request;

    private Recorder? _recorder;
    private LocalVoice? _tappedVoice;
    private VoiceTap? _tap;
    private bool _unityMic;
    private AudioClip? _micClip;

    private AudioSource _source = null!;
    private AudioClip? _speech;
    private JarvisCaption? _caption;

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
        _caption?.Destroy();
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        try
        {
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
        StartCoroutine(Pipeline(null, text, _request));
    }

    // ------------------------------------------------------------------ microphone

    /// <summary>Puts a tap on the game's outgoing voice whenever a new voice stream appears (one per room).</summary>
    private void TrackVoice()
    {
        NetworkSystem? ns = NetworkSystem.Instance;
        Recorder? rec = ns != null ? ns.localRecorder : null;
        _recorder = rec;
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

    /// <summary>The game records with Unity's microphone right now, so Jarvis must not open it too.</summary>
    private bool UnityMicTaken()
    {
        Recorder? rec = _recorder;
        return (rec != null && rec.IsRecording && rec.MicrophoneType == Recorder.MicType.Unity) || Microphone.IsRecording(null);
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
        else if (Microphone.devices.Length > 0 && !UnityMicTaken())
        {
            _micClip = Microphone.Start(null, false, MaxListenSeconds, UnityMicRate);
            _unityMic = true;
            if (_micClip == null)
            {
                Fail("Couldn't open your microphone.");
                return;
            }
        }
        else
        {
            Fail("Can't hear your microphone. Is it muted in Gorilla Tag?");
            return;
        }

        State = Phase.Listening;
        Caption().Show("LISTENING...", JarvisCaption.Tone.Listening, 0f);
        HandInput.Haptic(leftHand, 0.3f, 0.05f);
    }

    private void TickListening()
    {
        bool full = Time.unscaledTime - _listenStart >= MaxListenSeconds;
        bool lostVoice = !_unityMic && (_tap == null || !_tap.Flowing);
        if (full || lostVoice)
            StopListening();
    }

    private void StopListening()
    {
        float[]? samples = null;
        int rate = 0, channels = 1, count = 0;
        if (_unityMic)
        {
            AudioClip? clip = _micClip;
            int pos = Microphone.GetPosition(null);
            Microphone.End(null);
            if (clip != null)
            {
                channels = clip.channels;
                rate = clip.frequency;
                count = Mathf.Clamp(pos, 0, clip.samples) * channels;
                if (count > 0)
                {
                    samples = new float[count];
                    ClipGetData(clip, samples);
                }
                Destroy(clip);
            }
            _micClip = null;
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
        Remember("user", LastHeard);
        Remember("assistant", answer);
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

    private static IEnumerator Transcribe(byte[] wav, Result result)
    {
        var form = new List<IMultipartFormSection>
        {
            new MultipartFormFileSection("file", wav, "speech.wav", "audio/wav"),
            new MultipartFormDataSection("model", Settings.JarvisSttModel != null ? Settings.JarvisSttModel.Value.Trim() : "whisper-1"),
        };
        UnityWebRequest req;
        try
        {
            req = UnityWebRequest.Post(AudioBase() + "/audio/transcriptions", form);
            req.timeout = TimeoutSeconds;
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

    private IEnumerator Chat(string question, Result result)
    {
        var messages = new JArray
        {
            new JObject { ["role"] = "system", ["content"] = SystemPrompt },
            new JObject { ["role"] = "system", ["content"] = LobbyContext() },
        };
        foreach (KeyValuePair<string, string> m in _history)
            messages.Add(new JObject { ["role"] = m.Key, ["content"] = m.Value });
        messages.Add(new JObject { ["role"] = "user", ["content"] = question });

        var body = new JObject
        {
            ["model"] = Settings.AiModel != null ? Settings.AiModel.Value.Trim() : "",
            ["max_tokens"] = 220,
            ["temperature"] = 0.6,
            ["messages"] = messages,
        };

        UnityWebRequest req;
        try
        {
            req = JsonPost(AiClient.ChatEndpoint(), body, Settings.AiApiKey != null ? Settings.AiApiKey.Value.Trim() : "");
        }
        catch (Exception ex)
        {
            result.Error = "Bad AI URL: " + ex.Message;
            yield break;
        }

        using (req)
        {
            yield return req.SendWebRequest();
            string text = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
            if (req.result != UnityWebRequest.Result.Success)
            {
                result.Error = Failure("AI", req, text);
                yield break;
            }
            try
            {
                string? content = (string?)JObject.Parse(text)["choices"]?[0]?["message"]?["content"];
                content = AiClient.StripThinking(content ?? "");
                if (content.Length == 0)
                    result.Error = "The AI returned an empty answer.";
                else
                    result.Text = content;
            }
            catch (Exception ex)
            {
                result.Error = "Couldn't read the AI answer: " + ex.Message;
            }
        }
    }

    private static IEnumerator Speech(string text, Action<byte[]> done, Action<string> failed)
    {
        if (text.Length > MaxSpokenChars)
            text = text.Substring(0, MaxSpokenChars);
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
        sb.Append("Local time: ").Append(DateTime.Now.ToString("HH:mm", inv)).AppendLine(".");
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
            Microphone.End(null);
            if (_micClip != null)
                Destroy(_micClip);
            _micClip = null;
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

    private static System.Reflection.MethodInfo? s_getData;

    /// <summary>
    /// AudioClip.GetData(float[], int), called by reflection: the compiler also sees a Span overload, and Span is
    /// missing from the .NET Framework reference assemblies this project builds against.
    /// </summary>
    private static void ClipGetData(AudioClip clip, float[] samples)
    {
        s_getData ??= typeof(AudioClip).GetMethod("GetData", new[] { typeof(float[]), typeof(int) });
        s_getData?.Invoke(clip, new object[] { samples, 0 });
    }
}
