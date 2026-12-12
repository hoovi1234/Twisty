using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using Twisty.Config;
using Twisty.Players;
using UnityEngine;
using UnityEngine.Networking;

namespace Twisty.Ai;

/// <summary>
/// Asks an OpenAI-compatible chat-completions endpoint (<see cref="Settings.AiUrl"/>) whether a player seems to
/// be cheating, giving it the telemetry Twisty has: speed and reach (now and 10 s peak), FPS, ping, platform,
/// account age, flags with reasons. One answer is kept per player (and one for the whole lobby); the UI polls
/// <see cref="Stamp"/>. Requests run as coroutines on the plugin object, on the main thread.
/// <para>With the Claude Code choice (<see cref="ClaudeCode"/>) the same question goes through the player's Claude Code
/// instead of the endpoint.</para>
/// <para>Sent data: player display names, the numbers above and flag reasons. Not sent: user IDs, room code.</para>
/// </summary>
internal static class AiClient
{
    internal enum State { Idle, Asking, Done, Failed }

    internal sealed class Answer
    {
        public State State;
        public string Text = "";
        public string Question = "";
        public float AskedAt;
    }

    /// <summary>Key for the whole-lobby answer.</summary>
    internal const string LobbyKey = "<lobby>";

    private const int TimeoutSeconds = 60;
    private const int MaxTokens = 400;

    private static readonly Dictionary<string, Answer> s_answers = new(StringComparer.Ordinal);
    private static readonly Regex s_think = new("<think>.*?</think>", RegexOptions.Singleline | RegexOptions.IgnoreCase);

    /// <summary>Bumped whenever any answer changes state.</summary>
    internal static int Stamp { get; private set; }

    internal static bool Configured => ClaudeCode.Selected || (Settings.AiUrl != null && !string.IsNullOrWhiteSpace(Settings.AiUrl.Value));

    /// <summary>Key for the AI tab's connection test.</summary>
    internal const string TestKey = "<test>";

    private const string TestPrompt = "You check that an AI connection works. Reply with exactly: It works.";

    internal static string KeyFor(PlayerInfo info) =>
        !string.IsNullOrEmpty(info.UserId) ? info.UserId : "actor:" + info.ActorNumber.ToString(CultureInfo.InvariantCulture);

    internal static Answer? Get(string key) => s_answers.TryGetValue(key, out Answer a) ? a : null;

    private const string SystemPrompt =
        "You help a Gorilla Tag player judge whether other players are cheating, using telemetry from a client-side "
        + "checker mod. Gorilla Tag is a VR game where players move by pushing off surfaces with their arms. "
        + "Telemetry is noisy: lag, packet loss, weak or overheating headsets and harmless mods cause odd values. "
        + "The mod's thresholds (scaled to normal player size): synced speed above 25 m/s for several packets is "
        + "flagged as SPEED; hand reach from the head above 1.45 m for over 1.5 s is flagged as LONG ARMS. Brief "
        + "peaks can come from lag, flings, ropes or being carried. Running at 60 FPS or below is bannable in "
        + "Gorilla Tag; Quest headsets normally run at 72 FPS or more. Mod flags are signals, not proof; several independent strong "
        + "signals matter more than one. "
        + "Answer for someone reading on a small VR screen: start with exactly one verdict - LIKELY CHEATING, "
        + "SUSPICIOUS, PROBABLY CLEAN or NOT ENOUGH DATA - then at most three short sentences naming the evidence "
        + "that decided it. Plain text, no markdown, no lists.";

    /// <summary>Asks about one player. <paramref name="question"/> is optional (desktop window).</summary>
    internal static void AskAboutPlayer(PlayerInfo info, string? question)
    {
        var sb = new StringBuilder(512);
        sb.AppendLine("Player telemetry:");
        AppendPlayer(sb, info, Time.time);
        if (!string.IsNullOrWhiteSpace(question))
            sb.AppendLine().Append("Question: ").AppendLine(question!.Trim());
        else
            sb.AppendLine().AppendLine("Is this player cheating?");
        Start(KeyFor(info), question ?? "", sb.ToString());
    }

    /// <summary>Asks about everyone in the room at once.</summary>
    internal static void AskAboutLobby(string? question)
    {
        PlayerTracker? tracker = PlayerTracker.Instance;
        var sb = new StringBuilder(2048);
        sb.AppendLine("Telemetry for every other player in the room:");
        if (tracker != null)
        {
            float t = Time.time;
            foreach (PlayerInfo p in tracker.Players)
            {
                sb.AppendLine("---");
                AppendPlayer(sb, p, t);
            }
        }
        sb.AppendLine().Append("Question: ").AppendLine(string.IsNullOrWhiteSpace(question)
            ? "Which of these players, if any, are likely cheating? Give a verdict per suspicious player."
            : question!.Trim());
        Start(LobbyKey, question ?? "", sb.ToString());
    }

    private static void AppendPlayer(StringBuilder sb, PlayerInfo p, float t)
    {
        var inv = CultureInfo.InvariantCulture;
        sb.Append("Name: ").AppendLine(p.DisplayName);
        sb.Append("Platform: ").Append(p.Platform.Short).Append(" (detected via ").Append(string.IsNullOrEmpty(p.Platform.Source) ? "unknown" : p.Platform.Source).AppendLine(")");
        if (p.IsMaster)
            sb.AppendLine("Master client: yes");
        if (AccountAge.Get(p.UserId, out DateTime created) == AccountAge.State.Ready)
            sb.Append("Account created: ").Append(created.ToString("yyyy-MM-dd", inv))
              .Append(" (").Append(((int)(DateTime.UtcNow - created).TotalDays).ToString(inv)).AppendLine(" days ago)");
        if (!p.HasPacket)
        {
            sb.AppendLine("No movement data received yet.");
        }
        else
        {
            sb.Append("FPS now/avg/min10s: ").Append(p.Fps.ToString(inv)).Append('/').Append(p.AvgFps.ToString(inv)).Append('/').Append(p.MinFps.ToString(inv)).AppendLine();
            sb.Append("Ping ms: ").AppendLine(p.Ping.ToString(inv));
            sb.Append("Speed m/s now / peak 10s: ").Append(Num(p.SpeedNow)).Append(" / ").AppendLine(Num(p.SpeedPeak.Get(t)));
            sb.Append("Hand reach m now / peak 10s: ").Append(Num(p.ReachNow)).Append(" / ").AppendLine(Num(p.ReachPeak.Get(t)));
        }
        sb.Append("Seconds observed: ").AppendLine(((int)(t - p.TrackedSince)).ToString(inv));

        int n = 0;
        for (int i = 0; i < SuspicionInfo.All.Length; i++)
        {
            Suspicion flag = SuspicionInfo.All[i];
            if (!p.HasFlag(flag))
                continue;
            if (n++ == 0)
                sb.AppendLine("Active flags:");
            sb.Append("- ").Append(SuspicionInfo.Label(flag)).Append(" [").Append(SuspicionInfo.SeverityOf(flag)).Append("]: ")
              .Append(p.GetReason(flag)).Append(" (").Append(SuspicionInfo.Describe(flag)).AppendLine(")");
        }
        if (n == 0)
            sb.AppendLine("Active flags: none");
    }

    private static string Num(float v) => v < 0f ? "unknown" : v.ToString("0.0", CultureInfo.InvariantCulture);

    /// <summary>Asks a tiny question through whichever AI the AI tab picked, to show that it answers.</summary>
    internal static void Test() => Start(TestKey, "", "Does this connection work?", TestPrompt);

    private static void Start(string key, string question, string userMessage, string system = SystemPrompt)
    {
        if (!s_answers.TryGetValue(key, out Answer answer))
        {
            answer = new Answer();
            s_answers[key] = answer;
        }
        if (answer.State == State.Asking)
            return;

        answer.Question = question;
        answer.AskedAt = Time.unscaledTime;
        if (!Configured)
        {
            Finish(answer, State.Failed, "AI is not set up. Open the desktop window (F2), AI tab: pick Claude Code, or enter an endpoint URL.");
            return;
        }

        answer.State = State.Asking;
        answer.Text = "";
        Stamp++;
        Plugin.Instance.StartCoroutine(ClaudeCode.Selected ? AskClaude(answer, system, userMessage) : Send(answer, system, userMessage));
    }

    private static string Endpoint() => ChatEndpoint();

    internal static string ChatEndpoint() => BaseUrl(Settings.AiUrl.Value) + "/chat/completions";

    /// <summary>An endpoint URL without a trailing slash or <c>/chat/completions</c>, so other API paths can be added.</summary>
    internal static string BaseUrl(string url)
    {
        url = (url ?? "").Trim().TrimEnd('/');
        const string chat = "/chat/completions";
        return url.EndsWith(chat, StringComparison.OrdinalIgnoreCase) ? url.Substring(0, url.Length - chat.Length) : url;
    }

    private static IEnumerator AskClaude(Answer answer, string system, string userMessage)
    {
        ClaudeCode.Job job = ClaudeCode.Ask(system, userMessage);
        yield return ClaudeCode.Wait(job);
        string text = StripThinking(job.Text ?? "");
        if (job.Error != null)
            Finish(answer, State.Failed, job.Error);
        else if (text.Length == 0)
            Finish(answer, State.Failed, "The AI returned an empty answer.");
        else
            Finish(answer, State.Done, text);
    }

    private static IEnumerator Send(Answer answer, string system, string userMessage)
    {
        var body = new JObject
        {
            ["model"] = Settings.AiModel != null ? Settings.AiModel.Value.Trim() : "",
            ["max_tokens"] = MaxTokens,
            ["temperature"] = 0.2,
            ["messages"] = new JArray
            {
                new JObject { ["role"] = "system", ["content"] = system },
                new JObject { ["role"] = "user", ["content"] = userMessage },
            },
        };
        byte[] payload = Encoding.UTF8.GetBytes(body.ToString(Newtonsoft.Json.Formatting.None));

        UnityWebRequest req;
        try
        {
            req = new UnityWebRequest(Endpoint(), "POST")
            {
                uploadHandler = new UploadHandlerRaw(payload),
                downloadHandler = new DownloadHandlerBuffer(),
                timeout = TimeoutSeconds,
            };
            req.SetRequestHeader("Content-Type", "application/json");
            string key = Settings.AiApiKey != null ? Settings.AiApiKey.Value.Trim() : "";
            if (key.Length > 0)
                req.SetRequestHeader("Authorization", "Bearer " + key);
        }
        catch (Exception ex)
        {
            Finish(answer, State.Failed, "Bad AI URL: " + ex.Message);
            yield break;
        }

        using (req)
        {
            yield return req.SendWebRequest();

            string text = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
            if (req.result != UnityWebRequest.Result.Success)
            {
                string detail = ErrorMessage(text);
                Finish(answer, State.Failed, "AI request failed (" + (req.responseCode > 0 ? "HTTP " + req.responseCode : req.error) + ")"
                    + (detail.Length > 0 ? ": " + detail : "."));
                yield break;
            }

            try
            {
                JObject json = JObject.Parse(text);
                string? content = (string?)json["choices"]?[0]?["message"]?["content"];
                if (string.IsNullOrWhiteSpace(content))
                {
                    Finish(answer, State.Failed, "The AI returned an empty answer.");
                    yield break;
                }
                content = StripThinking(content!);
                Finish(answer, State.Done, content);
            }
            catch (Exception ex)
            {
                Finish(answer, State.Failed, "Could not read the AI response: " + ex.Message);
            }
        }
    }

    /// <summary>Removes a reasoning model's &lt;think&gt; block and surrounding whitespace.</summary>
    internal static string StripThinking(string content) => s_think.Replace(content, "").Trim();

    internal static string ErrorMessage(string body)
    {
        if (string.IsNullOrEmpty(body))
            return "";
        try
        {
            JObject json = JObject.Parse(body);
            string? msg = (string?)json["error"]?["message"] ?? (string?)json["error"] ?? (string?)json["message"] ?? (string?)json["detail"];
            if (!string.IsNullOrEmpty(msg))
                return msg!.Length > 160 ? msg.Substring(0, 160) : msg;
        }
        catch
        {
            // Not JSON; fall through.
        }
        return body.Length > 160 ? body.Substring(0, 160) : body;
    }

    private static void Finish(Answer answer, State state, string text)
    {
        answer.State = state;
        answer.Text = text;
        Stamp++;
    }
}
