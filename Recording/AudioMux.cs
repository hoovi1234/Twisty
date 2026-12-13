using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Twisty.Recording;

/// <summary>
/// Adds a recording's sound to its finished MP4: a second ffmpeg run copies the video as it is and encodes the game
/// track and the mic track (mixed) to AAC. Runs on the recorder's closing thread, never the main thread. When it
/// can't, the video stays as it is and the sound stays next to it as WAV files, so nothing is lost.
/// </summary>
internal static class AudioMux
{
    /// <summary>Outcomes of a finished video (<see cref="Recorder.LastSaveResult"/>).</summary>
    internal const int Saved = 1, SavedNoSound = 2, Failed = 3;

    private const int TimeoutMs = 10 * 60 * 1000;

    /// <summary>Adds the sound; returns <see cref="Saved"/>, <see cref="SavedNoSound"/> or <see cref="Failed"/>.</summary>
    internal static int Run(string ffmpeg, string video, bool videoOk, AudioCapture audio, float micVolume,
        ConcurrentQueue<KeyValuePair<bool, string>> notes)
    {
        PcmTrack game = audio.Game, mic = audio.Mic;
        bool hasGame = Keep(game), hasMic = Keep(mic);
        if (!hasGame && !hasMic)
        {
            string? err = game.Error ?? mic.Error;
            if (err != null)
                notes.Enqueue(Note(false, "Recording the sound failed: " + err));
            else if (game.Enabled || mic.Enabled)
                notes.Enqueue(Note(false, "The video has no sound: none reached the recorder (no game sound, and the mic was muted or not in a room)."));
            return videoOk ? SavedNoSound : Failed;
        }
        if (!videoOk || !File.Exists(video) || new FileInfo(video).Length == 0)
        {
            notes.Enqueue(Note(false, "The video didn't finish, so its sound was kept on its own: " + Wavs(game, mic, hasGame, hasMic)));
            return Failed;
        }

        string temp = Path.Combine(Path.GetDirectoryName(video) ?? "", Path.GetFileNameWithoutExtension(video) + ".muxing.mp4");
        string mv = micVolume.ToString("0.00", CultureInfo.InvariantCulture);
        string inputs = "-i " + Quote(video) + (hasGame ? " -i " + Quote(game.Path) : "") + (hasMic ? " -i " + Quote(mic.Path) : "");
        string[] graphs;
        if (hasGame && hasMic)
        {
            graphs = new[]
            {
                "[2:a]volume=" + mv + "[m];[1:a][m]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0,apad[a]",
                // Older ffmpeg builds (a Recording.FfmpegPath of your own) have no normalize; amix then halves both.
                "[2:a]volume=" + mv + "[m];[1:a][m]amix=inputs=2:duration=longest,volume=2,apad[a]",
            };
        }
        else
        {
            graphs = new[] { hasMic ? "[1:a]volume=" + mv + ",apad[a]" : "[1:a]apad[a]" };
        }

        string? error = null;
        foreach (string graph in graphs)
        {
            string args = "-hide_banner -nostdin -loglevel error -y " + inputs + " -filter_complex \"" + graph + "\""
                + " -map 0:v:0 -map \"[a]\" -c:v copy -c:a aac -b:a 160k -shortest -movflags +faststart " + Quote(temp);
            error = Exec(ffmpeg, args);
            if (error == null && File.Exists(temp) && new FileInfo(temp).Length > 0)
            {
                try
                {
                    File.Delete(video);
                    File.Move(temp, video);
                }
                catch (Exception ex)
                {
                    notes.Enqueue(Note(false, "Couldn't put the video with sound in place (" + ex.Message + "); it is " + temp));
                    return File.Exists(video) ? SavedNoSound : Failed;
                }
                TryDelete(game.Path);
                TryDelete(mic.Path);
                notes.Enqueue(Note(true, "sound added to " + video + (hasGame && hasMic ? " (game + mic)" : hasMic ? " (mic)" : " (game)")));
                return Saved;
            }
            error ??= "no output";
        }
        TryDelete(temp);
        notes.Enqueue(Note(false, "Couldn't add the sound to the video (" + error + "). It is next to it: " + Wavs(game, mic, hasGame, hasMic)));
        return SavedNoSound;
    }

    /// <summary>True when the track has sound; an empty file is deleted.</summary>
    private static bool Keep(PcmTrack t)
    {
        if (t.HasAudio)
            return true;
        TryDelete(t.Path);
        return false;
    }

    private static string Wavs(PcmTrack game, PcmTrack mic, bool hasGame, bool hasMic) =>
        hasGame && hasMic ? game.Path + " and " + mic.Path : hasGame ? game.Path : mic.Path;

    /// <summary>Runs ffmpeg to the end. Null when it succeeded, else its last error line.</summary>
    private static string? Exec(string ffmpeg, string args)
    {
        string? last = null;
        try
        {
            var psi = new ProcessStartInfo(ffmpeg, args)
            {
                UseShellExecute = false,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using Process? p = Process.Start(psi);
            if (p == null)
                return "ffmpeg didn't start";
            p.ErrorDataReceived += (_, e) =>
            {
                if (!string.IsNullOrEmpty(e.Data))
                    last = e.Data;
            };
            p.BeginErrorReadLine();
            if (!p.WaitForExit(TimeoutMs))
            {
                p.Kill();
                return "ffmpeg took too long";
            }
            p.WaitForExit();   // flushes the stderr reader
            return p.ExitCode == 0 ? null : last ?? "exit code " + p.ExitCode;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    private static string Quote(string path) => "\"" + path + "\"";

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
            // Left behind; harmless.
        }
    }

    private static KeyValuePair<bool, string> Note(bool ok, string text) => new(ok, text);
}
