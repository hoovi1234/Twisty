using System;
using System.Collections;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Threading.Tasks;
using BepInEx;
using Twisty.Config;
using UnityEngine;
using UnityEngine.Networking;

namespace Twisty.Recording;

/// <summary>
/// Finds ffmpeg for video recording, and fetches it once when there is none: a pinned Windows build (the game is a
/// Windows program, also under Proton) from ffbinaries' GitHub releases, checked against a fixed SHA-256 before it
/// is unpacked to <c>BepInEx/Twisty/ffmpeg/ffmpeg.exe</c>. Only starts when a recording needs video and no ffmpeg is
/// found; the download sends nothing but the request for that file.
/// </summary>
internal static class FfmpegSetup
{
    private const string Url = "https://github.com/ffbinaries/ffbinaries-prebuilt/releases/download/v6.1/ffmpeg-6.1-win-64.zip";
    private const string Sha256 = "b0fb4bcef9d4b5f7a77d2e4854f80d4ce3e43809bc29fd1f97caa1b467f96993";
    internal const int DownloadMb = 55;

    internal enum State { Idle, Downloading, Unpacking, Ready, Failed }

    internal static State Current { get; private set; }
    /// <summary>Download progress, 0 to 1.</summary>
    internal static float Progress { get; private set; }
    internal static string? Error { get; private set; }
    internal static bool Busy => Current is State.Downloading or State.Unpacking;

    internal static string Folder => Path.Combine(Paths.BepInExRootPath, "Twisty", "ffmpeg");
    internal static string LocalExe => Path.Combine(Folder, "ffmpeg.exe");

    /// <summary>
    /// The ffmpeg to run: <c>Recording.FfmpegPath</c> when set to a path of your own, else the downloaded copy, else
    /// one on PATH. Null when there is none (call <see cref="Begin"/>).
    /// </summary>
    internal static string? Executable
    {
        get
        {
            // Cached for a moment: the desktop window asks every frame, and the PATH search touches the disk.
            string configured = Settings.FfmpegPath != null ? Settings.FfmpegPath.Value.Trim() : "";
            float now = Time.unscaledTime;
            if (s_checked && now - s_checkedAt < 2f && string.Equals(configured, s_checkedFor, StringComparison.Ordinal))
                return s_found;
            s_checked = true;
            s_checkedAt = now;
            s_checkedFor = configured;
            if (configured.Length > 0 && !IsBareName(configured))
                s_found = configured;
            else
                s_found = File.Exists(LocalExe) ? LocalExe : FindOnPath();
            return s_found;
        }
    }

    private static bool s_checked;
    private static float s_checkedAt;
    private static string s_checkedFor = "";
    private static string? s_found;

    private static bool IsBareName(string s) =>
        string.Equals(s, "ffmpeg", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "ffmpeg.exe", StringComparison.OrdinalIgnoreCase);

    private static string? FindOnPath()
    {
        string? path = System.Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return null;
        foreach (string dir in path!.Split(Path.PathSeparator))
        {
            if (dir.Trim().Length == 0)
                continue;
            try
            {
                string exe = Path.Combine(dir.Trim(), "ffmpeg.exe");
                if (File.Exists(exe))
                    return exe;
            }
            catch (ArgumentException)
            {
                // A malformed PATH entry; skip it.
            }
        }
        return null;
    }

    /// <summary>Starts the one-time download on <paramref name="host"/> unless it is already running.</summary>
    internal static void Begin(MonoBehaviour host)
    {
        if (Busy)
            return;
        Current = State.Downloading;
        Progress = 0f;
        Error = null;
        host.StartCoroutine(Run());
    }

    private static IEnumerator Run()
    {
        string folder = Folder;
        string zip = Path.Combine(folder, "ffmpeg-download.zip");
        try
        {
            Directory.CreateDirectory(folder);
        }
        catch (Exception ex)
        {
            Fail("cannot create " + folder + ": " + ex.Message);
            yield break;
        }

        Log.Info("[Recorder] downloading ffmpeg from " + Url);
        using (var req = new UnityWebRequest(Url, UnityWebRequest.kHttpVerbGET))
        {
            req.downloadHandler = new DownloadHandlerFile(zip) { removeFileOnAbort = true };
            req.timeout = 900;
            UnityWebRequestAsyncOperation op = req.SendWebRequest();
            while (!op.isDone)
            {
                Progress = req.downloadProgress;
                yield return null;
            }
            if (req.result != UnityWebRequest.Result.Success)
            {
                Fail("download failed: " + req.error);
                yield break;
            }
        }

        Current = State.Unpacking;
        Progress = 1f;
        Task unpack = Task.Run(() => Unpack(zip, LocalExe));
        while (!unpack.IsCompleted)
            yield return null;
        if (unpack.IsFaulted)
        {
            Fail(unpack.Exception?.GetBaseException().Message ?? "unpack failed");
            yield break;
        }
        Current = State.Ready;
        s_checked = false;
        Log.Info("[Recorder] ffmpeg ready at " + LocalExe);
    }

    /// <summary>Checks the archive's SHA-256, then writes its ffmpeg.exe to <paramref name="exe"/>. Background thread.</summary>
    private static void Unpack(string zip, string exe)
    {
        try
        {
            using (FileStream fs = File.OpenRead(zip))
            using (var sha = SHA256.Create())
            {
                string hex = BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
                if (!string.Equals(hex, Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("the download didn't match its checksum");
            }

            string part = exe + ".part";
            using (FileStream fs = File.OpenRead(zip))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                ZipArchiveEntry? entry = archive.GetEntry("ffmpeg.exe") ?? throw new InvalidDataException("no ffmpeg.exe in the download");
                using Stream src = entry.Open();
                using FileStream dst = File.Create(part);
                src.CopyTo(dst);
            }
            if (File.Exists(exe))
                File.Delete(exe);
            File.Move(part, exe);
        }
        finally
        {
            try
            {
                File.Delete(zip);
            }
            catch (IOException)
            {
                // Left behind; the next download overwrites it.
            }
        }
    }

    private static void Fail(string message)
    {
        Error = "Getting ffmpeg: " + message;
        Current = State.Failed;
        Log.Warn("[Recorder] " + Error);
    }
}
