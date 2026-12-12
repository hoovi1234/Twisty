using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using BepInEx;
using Newtonsoft.Json.Linq;
using Twisty.Config;
using Twisty.Utilities;

namespace Twisty.Ai;

/// <summary>
/// The "Claude Code" AI choice: each question runs the player's own Claude Code once in print mode
/// (<c>claude -p</c>), so it answers with their sign-in and no API key is pasted into Twisty. Used for Ask AI, Jarvis's
/// answers (its tools go through a JSON reply schema, see <c>JarvisController.ChatClaude</c>) and Jarvis's vision.
/// <para>
/// Claude Code runs with no tools, MCP servers, settings files, slash commands or saved session, from an empty
/// folder, with Twisty's own system prompt. Questions go in as one stream-json user message (text, and a JPEG for
/// vision); the answer is the final <c>result</c> event.
/// </para>
/// <para>
/// Under Proton the game is a Windows program and Claude Code a Linux one, and Wine can't connect pipes to a Linux
/// process, so a small shell script (<c>run.sh</c>, written to <c>BepInEx/cache/Twisty/claude</c>) runs it with
/// files: <c>&lt;job&gt;.in</c>, <c>.sys</c> and <c>.schema</c> in, <c>.out</c> and <c>.err</c> back, and <c>.done</c>
/// (the exit code) last. On Windows, <c>claude.exe</c> is run directly with redirected streams.
/// </para>
/// Jobs run on a thread-pool thread; the main thread only polls <see cref="Job.Done"/>.
/// </summary>
internal static class ClaudeCode
{
    internal sealed class Job
    {
        /// <summary>Set last, after the other fields.</summary>
        internal volatile bool Done;
        /// <summary>The answer text (with a schema, the JSON as text).</summary>
        internal string? Text;
        /// <summary>The answer as JSON when a schema was given and Claude Code returned it.</summary>
        internal JObject? Structured;
        /// <summary>Why there is no answer, for the player.</summary>
        internal string? Error;
    }

    /// <summary>Model aliases on the AI tab, with their labels.</summary>
    internal static readonly string[] Models = { "haiku", "sonnet" };
    internal static readonly string[] ModelLabels = { "Haiku: fastest", "Sonnet: smarter" };

    private const int TimeoutSeconds = 150;
    private const string NotFound = "notfound";

    private static readonly object s_lock = new();
    private static string? s_dir;
    private static int s_next;

    /// <summary>The AI tab's "Who answers" is Claude Code.</summary>
    internal static bool Selected => Settings.AiProvider != null && Settings.AiProvider.Value == 1;

    internal static string Model
    {
        get
        {
            string m = (Settings.ClaudeModel?.Value ?? "").Trim();
            return m.Length > 0 ? m : Models[0];
        }
    }

    /// <summary>Starts one question. Returns at once; wait with <see cref="Wait"/>.</summary>
    internal static Job Ask(string system, string prompt, byte[]? jpeg = null, JObject? schema = null)
    {
        var job = new Job();
        string model = Model;
        string path = (Settings.ClaudePath?.Value ?? "").Trim();
        ThreadPool.QueueUserWorkItem(_ => Run(job, system, prompt, jpeg, schema, model, path));
        return job;
    }

    /// <summary>Waits (as a coroutine) until <paramref name="job"/> is done.</summary>
    internal static IEnumerator Wait(Job job)
    {
        while (!job.Done)
            yield return null;
    }

    // ------------------------------------------------------------------ background thread

    private static void Run(Job job, string system, string prompt, byte[]? jpeg, JObject? schema, string model, string path)
    {
        try
        {
            string input = Input(prompt, jpeg);
            string? schemaText = schema?.ToString(Newtonsoft.Json.Formatting.None);
            if (Wine.Detected)
                RunUnderWine(job, system, input, schemaText, model, path);
            else
                RunOnWindows(job, system, input, schemaText, model, path);
        }
        catch (Exception ex)
        {
            Log.Warn("Claude Code request failed: " + ex);
            job.Error = "Claude Code failed: " + ex.Message;
        }
        finally
        {
            job.Done = true;
        }
    }

    /// <summary>One stream-json user message: the picture first, then the text.</summary>
    private static string Input(string prompt, byte[]? jpeg)
    {
        var content = new JArray();
        if (jpeg != null)
        {
            content.Add(new JObject
            {
                ["type"] = "image",
                ["source"] = new JObject { ["type"] = "base64", ["media_type"] = "image/jpeg", ["data"] = Convert.ToBase64String(jpeg) },
            });
        }
        content.Add(new JObject { ["type"] = "text", ["text"] = prompt });
        var message = new JObject
        {
            ["type"] = "user",
            ["message"] = new JObject { ["role"] = "user", ["content"] = content },
        };
        return message.ToString(Newtonsoft.Json.Formatting.None) + "\n";
    }

    /// <summary>The working folder (with the script and an empty <c>empty</c> folder to run in), made on first use.</summary>
    private static string Dir()
    {
        lock (s_lock)
        {
            if (s_dir != null)
                return s_dir;
            string dir = Path.Combine(Paths.CachePath, "Twisty", "claude");
            Directory.CreateDirectory(Path.Combine(dir, "empty"));
            foreach (string old in Directory.GetFiles(dir))
            {
                try
                {
                    File.Delete(old);   // jobs left over from a crash, and last session's script
                }
                catch (IOException)
                {
                }
            }
            File.WriteAllText(Path.Combine(dir, "run.sh"), Script.Replace("\r", ""), Utf8);
            s_dir = dir;
            return dir;
        }
    }

    private static readonly UTF8Encoding Utf8 = new(false);

    private static void RunUnderWine(Job job, string system, string input, string? schema, string model, string path)
    {
        string? sh = File.Exists(@"Z:\bin\sh") ? @"Z:\bin\sh" : File.Exists(@"Z:\usr\bin\sh") ? @"Z:\usr\bin\sh" : null;
        if (sh == null)
        {
            job.Error = "Claude Code needs /bin/sh on Linux, and Twisty can't see it.";
            return;
        }
        string dir = Dir();
        string? unixDir = Wine.UnixPath(dir);
        if (unixDir == null)
        {
            job.Error = "Twisty can't find its own folder from Linux.";
            return;
        }

        string id = "job" + Interlocked.Increment(ref s_next);
        string Name(string ext) => Path.Combine(dir, id + ext);
        try
        {
            File.WriteAllText(Name(".in"), input, Utf8);
            File.WriteAllText(Name(".sys"), system, Utf8);
            if (schema != null)
                File.WriteAllText(Name(".schema"), schema, Utf8);

            string args = Wine.Quote(unixDir + "/run.sh") + " " + Wine.Quote(unixDir) + " " + id + " "
                + Wine.Quote(model) + " " + Wine.Quote(path);
            // Wine runs the Linux shell directly; its process handle is of no use, so drop it.
            Process.Start(new ProcessStartInfo(sh, args) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();

            string done = Name(".done");
            var clock = Stopwatch.StartNew();
            while (!File.Exists(done))
            {
                if (clock.Elapsed.TotalSeconds > TimeoutSeconds + 10)
                {
                    job.Error = "Claude Code didn't answer in time.";
                    return;
                }
                Thread.Sleep(100);
            }
            if (!int.TryParse(File.ReadAllText(done).Trim(), out int code))
                code = -1;
            string output = File.Exists(Name(".out")) ? File.ReadAllText(Name(".out"), Encoding.UTF8) : "";
            string errors = File.Exists(Name(".err")) ? File.ReadAllText(Name(".err"), Encoding.UTF8) : "";
            Read(job, output, errors, code);
        }
        finally
        {
            foreach (string ext in new[] { ".in", ".sys", ".schema", ".out", ".err", ".done", ".tmp" })
            {
                try
                {
                    File.Delete(Name(ext));
                }
                catch (IOException)
                {
                }
            }
        }
    }

    private static void RunOnWindows(Job job, string system, string input, string? schema, string model, string path)
    {
        string? exe = WindowsExe(path, out string prefix);
        if (exe == null)
        {
            job.Error = NotInstalled;
            return;
        }
        string dir = Dir();
        string id = "job" + Interlocked.Increment(ref s_next);
        string sys = Path.Combine(dir, id + ".sys");
        try
        {
            File.WriteAllText(sys, system, Utf8);
            var args = new StringBuilder(prefix);
            foreach (string a in Arguments(model, sys))
                args.Append(' ').Append(Wine.Quote(a));
            if (schema != null)
                args.Append(" --json-schema ").Append(Wine.Quote(schema));

            var psi = new ProcessStartInfo(exe, args.ToString())
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.Combine(dir, "empty"),
            };
            using Process process = Process.Start(psi) ?? throw new InvalidOperationException("Claude Code didn't start.");
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using (var stdin = new StreamWriter(process.StandardInput.BaseStream, Utf8))
                stdin.Write(input);
            if (!process.WaitForExit(TimeoutSeconds * 1000))
            {
                try
                {
                    process.Kill();
                }
                catch (InvalidOperationException)
                {
                }
                job.Error = "Claude Code didn't answer in time.";
                return;
            }
            Read(job, output.Result, errors.Result, process.ExitCode);
        }
        finally
        {
            try
            {
                File.Delete(sys);
            }
            catch (IOException)
            {
            }
        }
    }

    /// <summary>The flags for one question (as in <c>run.sh</c>), without the JSON schema.</summary>
    private static string[] Arguments(string model, string systemFile) => new[]
    {
        "-p", "--model", model, "--effort", "low", "--tools", "", "--strict-mcp-config", "--setting-sources", "",
        "--no-session-persistence", "--disable-slash-commands", "--input-format", "stream-json",
        "--output-format", "stream-json", "--verbose", "--system-prompt-file", systemFile,
    };

    /// <summary>
    /// Claude Code on Windows: the configured path, the native installer's <c>%USERPROFILE%\.local\bin\claude.exe</c>,
    /// <c>claude.exe</c> on PATH, or npm's package run with node (<paramref name="prefix"/> is then its script).
    /// </summary>
    private static string? WindowsExe(string configured, out string prefix)
    {
        prefix = "";
        if (configured.Length > 0)
            return File.Exists(configured) ? configured : null;
        string home = System.Environment.GetFolderPath(System.Environment.SpecialFolder.UserProfile);
        string local = Path.Combine(home, ".local", "bin", "claude.exe");
        if (File.Exists(local))
            return local;
        string[] dirs = (System.Environment.GetEnvironmentVariable("PATH") ?? "").Split(';');
        string? node = null;
        foreach (string d in dirs)
        {
            if (d.Trim().Length == 0)
                continue;
            try
            {
                string candidate = Path.Combine(d.Trim(), "claude.exe");
                if (File.Exists(candidate))
                    return candidate;
                if (node == null && File.Exists(Path.Combine(d.Trim(), "node.exe")))
                    node = Path.Combine(d.Trim(), "node.exe");
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry.
            }
        }
        string appData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData);
        string cli = Path.Combine(appData, "npm", "node_modules", "@anthropic-ai", "claude-code", "cli.js");
        if (node != null && File.Exists(cli))
        {
            prefix = Wine.Quote(cli);
            return node;
        }
        return null;
    }

    private const string NotInstalled =
        "Claude Code isn't installed, or Twisty can't find it. Install it (claude.com/claude-code), run claude once to "
        + "sign in, or set its path on the AI tab (F2).";

    /// <summary>Fills <paramref name="job"/> from Claude Code's output: the last <c>result</c> event, else the error.</summary>
    private static void Read(Job job, string output, string errors, int code)
    {
        JObject? result = null;
        string[] lines = output.Split('\n');
        for (int i = lines.Length - 1; i >= 0 && result == null; i--)
        {
            string line = lines[i].Trim();
            if (!line.StartsWith("{", StringComparison.Ordinal))
                continue;
            try
            {
                JObject json = JObject.Parse(line);
                if ((string?)json["type"] == "result")
                    result = json;
            }
            catch (Newtonsoft.Json.JsonException)
            {
                // A partial line.
            }
        }

        if (result == null)
        {
            job.Error = Problem(errors, code);
            return;
        }
        string text = ((string?)result["result"] ?? "").Trim();
        if ((bool?)result["is_error"] == true)
        {
            job.Error = "Claude Code: " + Short(text.Length > 0 ? text : (string?)result["subtype"] ?? "error");
            return;
        }
        job.Text = text;
        job.Structured = result["structured_output"] as JObject;
    }

    private static string Problem(string errors, int code)
    {
        if (code == 127 || errors.Trim() == NotFound)
            return NotInstalled;
        foreach (string raw in errors.Split('\n'))
        {
            string line = raw.Trim();
            // The Steam overlay's preload complaint isn't the problem.
            if (line.Length > 0 && line.IndexOf("LD_PRELOAD", StringComparison.Ordinal) < 0)
                return "Claude Code failed: " + Short(line);
        }
        return code == 124 ? "Claude Code didn't answer in time." : "Claude Code stopped (exit code " + code + ").";
    }

    private static string Short(string s) => s.Length > 200 ? s.Substring(0, 200) : s;

    /// <summary>Runs Claude Code under Wine. Arguments: job folder, job id, model, Claude Code path (empty = find it).</summary>
    private const string Script = @"#!/bin/sh
# Written by Twisty (Gorilla Tag mod) on every start: runs Claude Code for one AI question.
dir=$1 job=$2 model=$3 exe=$4
[ -n ""$HOME"" ] || HOME=$(getent passwd ""$(id -u)"" | cut -d: -f6)
export HOME
PATH=""$HOME/.local/bin:$HOME/.claude/local:$HOME/.npm-global/bin:$HOME/.bun/bin:$HOME/.volta/bin:/usr/local/bin:/usr/bin:/bin:$PATH""
export PATH
unset LD_PRELOAD
finish() { echo ""$1"" > ""$dir/$job.tmp"" && mv ""$dir/$job.tmp"" ""$dir/$job.done""; }
[ -n ""$exe"" ] || exe=$(command -v claude)
if [ -z ""$exe"" ] || [ ! -x ""$exe"" ]; then
  echo notfound > ""$dir/$job.err""
  finish 127
  exit 0
fi
cd ""$dir/empty"" || { finish 1; exit 0; }
set -- -p --model ""$model"" --effort low --tools """" --strict-mcp-config --setting-sources """" \
  --no-session-persistence --disable-slash-commands --input-format stream-json --output-format stream-json \
  --verbose --system-prompt-file ""$dir/$job.sys""
[ -f ""$dir/$job.schema"" ] && set -- ""$@"" --json-schema ""$(cat ""$dir/$job.schema"")""
if command -v timeout >/dev/null 2>&1; then
  timeout 150 ""$exe"" ""$@"" < ""$dir/$job.in"" > ""$dir/$job.out"" 2> ""$dir/$job.err""
else
  ""$exe"" ""$@"" < ""$dir/$job.in"" > ""$dir/$job.out"" 2> ""$dir/$job.err""
fi
finish $?
";
}
