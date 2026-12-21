using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using Twisty.Utilities;
using UnityEngine;

namespace Twisty.Jarvis;

/// <summary>
/// Jarvis's offline speech: Windows' own speech recognizer and voices (System.Speech, through PowerShell), used when
/// the speech service is down or unreachable, or always with <c>Jarvis.SpeechProvider = windows</c>. Nothing leaves the
/// PC. Not under Wine/Proton, which has neither PowerShell nor the speech engines.
/// <para>
/// Each job runs one PowerShell process on a background thread (the script goes in as -EncodedCommand, the audio and
/// text through files in the cache folder); the main thread polls <see cref="Job.Done"/> from a coroutine.
/// </para>
/// </summary>
internal static class WindowsSpeech
{
    private const int TimeoutMs = 25000;
    private const int RecognizeRate = 16000;

    internal sealed class Job
    {
        private volatile bool _done;

        public bool Done => _done;
        public string? Text { get; private set; }
        public byte[]? Audio { get; private set; }
        public string? Error { get; private set; }

        internal void Finish(string? text, byte[]? audio, string? error)
        {
            Text = text;
            Audio = audio;
            Error = error;
            _done = true;
        }
    }

    private static string PowerShell =>
        Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.System), "WindowsPowerShell", "v1.0", "powershell.exe");

    private static int s_available = -1;

    /// <summary>Windows (not Wine) with PowerShell. Checked once.</summary>
    internal static bool Available
    {
        get
        {
            if (s_available < 0)
            {
                try
                {
                    s_available = Application.platform == RuntimePlatform.WindowsPlayer && !Wine.Detected && File.Exists(PowerShell) ? 1 : 0;
                }
                catch (Exception)
                {
                    s_available = 0;
                }
            }
            return s_available == 1;
        }
    }

    /// <summary>Speech to text from a WAV (any rate and channels; converted to 16 kHz mono first).</summary>
    internal static Job Recognize(byte[] wav, string language)
    {
        var job = new Job();
        string dir = CacheDir();
        string lang = Clean(language);
        Run(job, () =>
        {
            float[]? samples = WavAudio.Decode(wav, out int rate, out int channels, out string? error);
            if (samples == null || samples.Length == 0)
                return (null, null, "couldn't read the recording: " + (error ?? "empty"));
            float[] mono = Resample(WavAudio.ToMono(samples, channels), rate, RecognizeRate);
            string path = Path.Combine(dir, "jarvis-heard.wav");
            File.WriteAllBytes(path, WavAudio.Encode16(mono, mono.Length, RecognizeRate, 1));
            string script =
                "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;"
                + "Add-Type -AssemblyName System.Speech;"
                + "$c=$null;foreach($r in [System.Speech.Recognition.SpeechRecognitionEngine]::InstalledRecognizers()){if($r.Culture.Name -eq '" + lang + "'){$c=$r.Culture}};"
                + "$e=if($c){New-Object System.Speech.Recognition.SpeechRecognitionEngine($c)}else{New-Object System.Speech.Recognition.SpeechRecognitionEngine};"
                + "$e.LoadGrammar((New-Object System.Speech.Recognition.DictationGrammar));"
                + "$e.SetInputToWaveFile('" + Quote(path) + "');"
                + "$o=@();for($i=0;$i -lt 40;$i++){$r=$e.Recognize();if(-not $r){break};$o+=$r.Text};$e.Dispose();"
                + "[Console]::Out.Write(($o -join ' '))";
            string text = Execute(script, out string? fail);
            return fail != null ? (null, null, fail) : (text.Trim(), null, null);
        });
        return job;
    }

    /// <summary>Text to speech as a 22 kHz mono WAV, in a male voice of <paramref name="language"/> when there is one.</summary>
    internal static Job Speak(string text, string language)
    {
        var job = new Job();
        string dir = CacheDir();
        string lang = Clean(language);
        Run(job, () =>
        {
            string txt = Path.Combine(dir, "jarvis-say.txt");
            string wav = Path.Combine(dir, "jarvis-say.wav");
            File.WriteAllText(txt, text, new UTF8Encoding(false));
            if (File.Exists(wav))
                File.Delete(wav);
            string script =
                "$ErrorActionPreference='Stop';$ProgressPreference='SilentlyContinue';Add-Type -AssemblyName System.Speech;"
                + "$s=New-Object System.Speech.Synthesis.SpeechSynthesizer;"
                + "$v=$s.GetInstalledVoices()|Where-Object{$_.Enabled -and $_.VoiceInfo.Culture.Name -eq '" + lang + "'}|Sort-Object{$_.VoiceInfo.Gender -ne 'Male'}|Select-Object -First 1;"
                + "if($v){$s.SelectVoice($v.VoiceInfo.Name)};"
                + "$f=New-Object System.Speech.AudioFormat.SpeechAudioFormatInfo(22050,[System.Speech.AudioFormat.AudioBitsPerSample]::Sixteen,[System.Speech.AudioFormat.AudioChannel]::Mono);"
                + "$s.SetOutputToWaveFile('" + Quote(wav) + "',$f);"
                + "$s.Speak([IO.File]::ReadAllText('" + Quote(txt) + "',[Text.Encoding]::UTF8));$s.Dispose()";
            Execute(script, out string? fail);
            if (fail != null)
                return (null, null, fail);
            if (!File.Exists(wav))
                return (null, null, "no audio came back");
            return (null, File.ReadAllBytes(wav), null);
        });
        return job;
    }

    private static void Run(Job job, Func<(string? text, byte[]? audio, string? error)> work)
    {
        var thread = new Thread(() =>
        {
            try
            {
                (string? text, byte[]? audio, string? error) = work();
                job.Finish(text, audio, error);
            }
            catch (Exception ex)
            {
                job.Finish(null, null, ex.Message);
            }
        })
        { IsBackground = true, Name = "Twisty Windows speech" };
        thread.Start();
    }

    /// <summary>Runs <paramref name="script"/> in PowerShell and returns its output. Background thread.</summary>
    private static string Execute(string script, out string? error)
    {
        error = null;
        var psi = new ProcessStartInfo(PowerShell,
            "-NoProfile -NonInteractive -ExecutionPolicy Bypass -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        using Process p = Process.Start(psi)!;
        var stderr = new StringBuilder();
        p.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null)
                stderr.AppendLine(e.Data);
        };
        p.BeginErrorReadLine();
        string output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(TimeoutMs))
        {
            try
            {
                p.Kill();
            }
            catch (InvalidOperationException)
            {
                // Already gone.
            }
            error = "Windows speech took too long";
            return "";
        }
        if (p.ExitCode != 0)
        {
            string msg = stderr.ToString().Trim();
            int nl = msg.IndexOf('\n');
            error = "Windows speech failed: " + (msg.Length == 0 ? "exit code " + p.ExitCode : nl > 0 ? msg.Substring(0, nl).Trim() : msg);
        }
        return output;
    }

    private static string CacheDir()
    {
        string dir = Path.Combine(BepInEx.Paths.CachePath, "Twisty");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static string Quote(string s) => s.Replace("'", "''");

    /// <summary>A language tag such as en-US, with anything else stripped (it goes into the script).</summary>
    private static string Clean(string language)
    {
        var sb = new StringBuilder(8);
        foreach (char ch in language ?? "")
        {
            if ((ch >= 'a' && ch <= 'z') || (ch >= 'A' && ch <= 'Z') || ch == '-')
                sb.Append(ch);
        }
        return sb.Length > 0 ? sb.ToString() : "en-US";
    }

    private static float[] Resample(float[] mono, int from, int to)
    {
        if (from == to || from <= 0 || mono.Length == 0)
            return mono;
        int n = (int)((long)mono.Length * to / from);
        var output = new float[n];
        double step = (double)from / to;
        for (int i = 0; i < n; i++)
        {
            double p = i * step;
            int a = (int)p;
            int b = Math.Min(a + 1, mono.Length - 1);
            float t = (float)(p - a);
            output[i] = mono[a] + (mono[b] - mono[a]) * t;
        }
        return output;
    }
}
