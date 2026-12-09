using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using BepInEx;

namespace Twisty.Media;

internal enum MediaCommand { PlayPause, Next, Previous }

/// <summary>An immutable snapshot of what the media controls can show. Compare by reference to spot changes.</summary>
internal sealed class MediaState
{
    public static readonly MediaState Idle = new(false, false, false, "");
    public static readonly MediaState WindowsKeys = new(true, false, false, "Sends media keys to Windows");
    public static readonly MediaState Starting = new(false, false, false, "Looking for a media player...");

    /// <summary>The buttons do something.</summary>
    public readonly bool CanControl;
    /// <summary>Playback state is known (only on Linux, where the player is asked directly).</summary>
    public readonly bool Known;
    public readonly bool Playing;
    /// <summary>What is playing, or why nothing is shown. Never null.</summary>
    public readonly string Line;

    public MediaState(bool canControl, bool known, bool playing, string line)
    {
        CanControl = canControl;
        Known = known;
        Playing = playing;
        Line = line;
    }
}

/// <summary>
/// Play/pause, next and previous for the desktop's media player.
/// <para>On Windows this presses the media keys. Under Proton/Wine media keys never leave Wine, so a small
/// Python helper (<c>mpris_helper.py</c>, embedded) is started as a native Linux process and talks MPRIS over the
/// session D-Bus. Wine can't connect pipes to a Linux process, so the two exchange small files in
/// <c>BepInEx/cache/Twisty</c>: commands go to <c>cmd</c>, the player's state comes back in <c>state</c>, and a token
/// in <c>alive</c> keeps the helper running (it exits on its own once the game is gone).</para>
/// Public members are main-thread; file I/O runs on a background thread.
/// </summary>
internal static class MediaControl
{
    private const byte VkMediaNext = 0xB0, VkMediaPrev = 0xB1, VkMediaPlayPause = 0xB3;
    private const uint KeyEventExtended = 0x1, KeyEventKeyUp = 0x2;

    private const int AliveEveryMs = 3000;
    /// <summary>The helper rewrites <c>state</c> at least every 5 s; older than this means it is gone.</summary>
    private const double StateStaleSecs = 15;
    private const int MaxHelperStarts = 3;

    private static readonly string[] PythonCandidates = { @"Z:\usr\bin\python3", @"Z:\usr\local\bin\python3", @"Z:\bin\python3" };

    private static volatile MediaState s_state = MediaState.Idle;
    private static bool s_started;
    private static bool s_wine;
    private static volatile bool s_stop;
    private static readonly ConcurrentQueue<string> s_commands = new();
    private static readonly AutoResetEvent s_wake = new(false);
    private static string? s_dir;

    public static MediaState State => s_state;

    /// <summary>Starts the backend the first time the controls are shown. Cheap afterwards.</summary>
    public static void Ensure()
    {
        if (s_started)
            return;
        s_started = true;
        try
        {
            s_wine = IsWine();
        }
        catch (Exception ex)
        {
            Log.Once("Media.DetectWine", ex);
        }
        if (!s_wine)
        {
            s_state = MediaState.WindowsKeys;
            return;
        }
        s_state = MediaState.Starting;
        var thread = new Thread(HelperLoop) { IsBackground = true, Name = "Twisty media" };
        thread.Start();
    }

    public static void Send(MediaCommand command)
    {
        Ensure();
        if (!s_state.CanControl)
            return;
        try
        {
            if (!s_wine)
            {
                byte vk = command switch
                {
                    MediaCommand.Next => VkMediaNext,
                    MediaCommand.Previous => VkMediaPrev,
                    _ => VkMediaPlayPause,
                };
                keybd_event(vk, 0, KeyEventExtended, UIntPtr.Zero);
                keybd_event(vk, 0, KeyEventExtended | KeyEventKeyUp, UIntPtr.Zero);
                return;
            }
            s_commands.Enqueue(command switch
            {
                MediaCommand.Next => "next",
                MediaCommand.Previous => "previous",
                _ => "playpause",
            });
            s_wake.Set();
        }
        catch (Exception ex)
        {
            Log.Once("Media.Send", ex);
        }
    }

    /// <summary>Stops the background thread and tells the helper to exit.</summary>
    public static void Shutdown()
    {
        s_stop = true;
        s_wake.Set();
        string? dir = s_dir;
        if (dir == null)
            return;
        try
        {
            File.AppendAllText(Path.Combine(dir, "cmd"), "quit\n");
            File.Delete(Path.Combine(dir, "alive"));
        }
        catch (Exception ex)
        {
            Log.Once("Media.Shutdown", ex);
        }
    }

    // ------------------------------------------------------------------ Linux helper (background thread)

    private static void HelperLoop()
    {
        try
        {
            RunHelper();
        }
        catch (Exception ex)
        {
            Log.Warn("Media control stopped: " + ex);
            s_state = new MediaState(false, false, false, "Media control failed (see log)");
        }
    }

    private static void RunHelper()
    {
        string? python = null;
        foreach (string candidate in PythonCandidates)
        {
            if (File.Exists(candidate))
            {
                python = candidate;
                break;
            }
        }
        if (python == null)
        {
            s_state = new MediaState(false, false, false, "Media control needs Python 3 on Linux");
            return;
        }

        string dir = Path.Combine(Paths.CachePath, "Twisty");
        Directory.CreateDirectory(dir);
        string script = Path.Combine(dir, "mpris_helper.py");
        using (Stream? res = typeof(MediaControl).Assembly.GetManifestResourceStream("Twisty.Media.mpris_helper.py"))
        {
            if (res == null)
                throw new InvalidOperationException("mpris_helper.py is missing from the DLL.");
            using var file = File.Create(script);
            res.CopyTo(file);
        }
        string? unixDir = UnixPath(dir);
        string? unixScript = UnixPath(script);
        if (unixDir == null || unixScript == null)
        {
            s_state = new MediaState(false, false, false, "Media control can't find its files under Wine");
            return;
        }
        s_dir = dir;

        string cmdPath = Path.Combine(dir, "cmd");
        string statePath = Path.Combine(dir, "state");
        string alivePath = Path.Combine(dir, "alive");
        string token = "";
        int starts = 0;
        DateTime startedAt = DateTime.MinValue;
        DateTime lastStateWrite = DateTime.MinValue;
        int lastAlive = 0;
        var pending = new StringBuilder();

        while (!s_stop)
        {
            DateTime stateWrite = File.Exists(statePath) ? File.GetLastWriteTimeUtc(statePath) : DateTime.MinValue;
            bool fresh = stateWrite > startedAt && (DateTime.UtcNow - stateWrite).TotalSeconds < StateStaleSecs;
            if (!fresh && (starts == 0 || (DateTime.UtcNow - startedAt).TotalSeconds > StateStaleSecs))
            {
                if (starts >= MaxHelperStarts)
                {
                    s_state = new MediaState(false, false, false, "Media helper keeps stopping (see log)");
                    Log.Warn("Media helper did not respond after " + MaxHelperStarts + " starts; giving up.");
                    return;
                }
                starts++;
                token = Guid.NewGuid().ToString("N");
                File.WriteAllText(alivePath, token);
                lastAlive = System.Environment.TickCount;
                if (File.Exists(cmdPath))
                    File.Delete(cmdPath);
                startedAt = DateTime.UtcNow;
                StartProcess(python, "-u \"" + unixScript + "\" \"" + unixDir + "\" " + token);
            }

            if (System.Environment.TickCount - lastAlive >= AliveEveryMs)
            {
                File.WriteAllText(alivePath, token);
                lastAlive = System.Environment.TickCount;
            }

            pending.Length = 0;
            while (s_commands.TryDequeue(out string? cmd))
                pending.Append(cmd).Append('\n');
            if (pending.Length > 0)
                File.AppendAllText(cmdPath, pending.ToString());

            if (fresh && stateWrite != lastStateWrite)
            {
                lastStateWrite = stateWrite;
                s_state = ParseState(File.ReadAllText(statePath, Encoding.UTF8));
            }

            s_wake.WaitOne(pending.Length > 0 ? 300 : 1000);
        }
    }

    private static void StartProcess(string python, string args)
    {
        var psi = new ProcessStartInfo(python, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        // Wine runs a Linux executable directly; the returned handle is of no use, so drop it.
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Lines from the helper: status (Playing/Paused/Stopped/None), player, title, artist.</summary>
    private static MediaState ParseState(string text)
    {
        string[] lines = text.Split('\n');
        string status = lines.Length > 0 ? lines[0].Trim() : "None";
        string player = lines.Length > 1 ? lines[1].Trim() : "";
        string title = lines.Length > 2 ? Printable(lines[2]) : "";
        string artist = lines.Length > 3 ? Printable(lines[3]) : "";
        if (status == "None" || status.Length == 0)
            return new MediaState(false, true, false, "No media player found");

        bool playing = status == "Playing";
        string line = title.Length == 0 ? player + " (" + status.ToLowerInvariant() + ")"
            : artist.Length == 0 ? title
            : title + " - " + artist;
        return new MediaState(true, true, playing, line);
    }

    /// <summary>Drops characters outside the Basic Multilingual Plane (emoji): the tablet font has no glyphs for them.</summary>
    private static string Printable(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (!char.IsSurrogate(c) && c != '\uFE0F')
                sb.Append(c);
        }
        return sb.ToString().Trim();
    }

    // ------------------------------------------------------------------ native

    private static bool IsWine()
    {
        IntPtr ntdll = GetModuleHandleW("ntdll.dll");
        return ntdll != IntPtr.Zero && GetProcAddress(ntdll, "wine_get_version") != IntPtr.Zero;
    }

    /// <summary>The Linux path of a Windows path, through Wine's <c>wine_get_unix_file_name</c>.</summary>
    private static string? UnixPath(string windowsPath)
    {
        IntPtr p = wine_get_unix_file_name(Path.GetFullPath(windowsPath));
        if (p == IntPtr.Zero)
            return null;
        try
        {
            int len = 0;
            while (Marshal.ReadByte(p, len) != 0)
                len++;
            byte[] bytes = new byte[len];
            Marshal.Copy(p, bytes, 0, len);
            return Encoding.UTF8.GetString(bytes);
        }
        finally
        {
            HeapFree(GetProcessHeap(), 0, p);
        }
    }

    [DllImport("user32.dll")]
    private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandleW(string lpModuleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, BestFitMapping = false, ThrowOnUnmappableChar = true)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr wine_get_unix_file_name(string dosPath);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetProcessHeap();

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool HeapFree(IntPtr hHeap, uint dwFlags, IntPtr lpMem);
}
