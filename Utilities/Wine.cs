using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Twisty.Utilities;

/// <summary>
/// Running under Wine/Proton, and turning game paths into Linux paths. Wine starts a Linux executable directly
/// (<c>Process.Start</c> with a <c>Z:\</c> path), but can't connect pipes to it, so Linux helpers exchange files.
/// </summary>
internal static class Wine
{
    private static int s_detected = -1;

    /// <summary>True under Wine or Proton. Cached after the first call.</summary>
    internal static bool Detected
    {
        get
        {
            if (s_detected < 0)
            {
                try
                {
                    IntPtr ntdll = GetModuleHandleW("ntdll.dll");
                    s_detected = ntdll != IntPtr.Zero && GetProcAddress(ntdll, "wine_get_version") != IntPtr.Zero ? 1 : 0;
                }
                catch (Exception ex)
                {
                    Log.Once("Wine.Detect", ex);
                    s_detected = 0;
                }
            }
            return s_detected == 1;
        }
    }

    /// <summary>The Linux path of a Windows path, through Wine's <c>wine_get_unix_file_name</c>; null if it has none.</summary>
    internal static string? UnixPath(string windowsPath)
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
