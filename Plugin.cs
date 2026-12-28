using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Logging;
using Twisty.Config;
using Twisty.Environment;
using Twisty.Patches;
using Twisty.Players;
using Twisty.UI;
using Twisty.Utilities;
using UnityEngine;

namespace Twisty;

[BepInPlugin(Constants.Guid, Constants.Name, Constants.Version)]
public class Plugin : BaseUnityPlugin
{
    public static Plugin Instance { get; private set; } = null!;

    internal static ManualLogSource Log = null!;

    private GameObject? _root;
    private bool _initialized;

    private void Awake()
    {
        Instance = this;
        Log = Logger;

        Settings.Init(Config);
        GlassTheme.LoadThemeSettings();
        HarmonyPatches.Patch();
        GorillaTagger.OnPlayerSpawned(() => MethodUtilities.Attempt(Init));
    }

    private void Init()
    {
        if (_initialized)
            return;
        _initialized = true;

        _root = new GameObject("Twisty");
        DontDestroyOnLoad(_root);

        // Order matters: the tracker must exist before the components that read it.
        AddComponentSafe<PlayerTracker>(_root);
        AddComponentSafe<Bots.BotManager>(_root);
        AddComponentSafe<NametagManager>(_root);
        AddComponentSafe<TabletController>(_root);
        AddComponentSafe<LaserPointer>(_root);
        AddComponentSafe<Recording.Recorder>(_root);
        AddComponentSafe<Recording.LocalMic>(_root);
        AddComponentSafe<HandCam.HandCamera>(_root);
        AddComponentSafe<Network.Share>(_root);
        AddComponentSafe<Jarvis.JarvisController>(_root);
        AddComponentSafe<DesktopMenu>(_root);
        AddComponentSafe<Protection.CrashGuard>(_root);
        AddComponentSafe<Hud>(_root);

        Twisty.Log.Info($"{Constants.Name} {Constants.Version} initialized.");
    }

    private static void AddComponentSafe<T>(GameObject go) where T : Component
    {
        try
        {
            go.AddComponent<T>();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("plugin.add." + typeof(T).Name, ex);
        }
    }

    private void Update()
    {
        try
        {
            EnvironmentController.Tick();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("plugin.env.tick", ex);
        }

        try
        {
            Network.Lobby.Tick();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once("plugin.lobby.tick", ex);
        }
    }

    private void OnDestroy()
    {
        Run(HarmonyPatches.Unpatch, "plugin.destroy.unpatch");
        Run(EnvironmentController.Shutdown, "plugin.destroy.env");
        Run(Media.MediaControl.Shutdown, "plugin.destroy.media");
        Run(GlassTheme.Dispose, "plugin.destroy.theme");

        if (_root != null)
            Destroy(_root);
    }

    private static void Run(Action action, string key)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Twisty.Log.Once(key, ex);
        }
    }
}

/// <summary>
/// Logging facade over the plugin's BepInEx logger.
/// <see cref="Once"/> reports an exception the first time a given site fails and stays
/// silent afterwards, so a broken per-frame callback can never spam the log.
/// Main-thread only.
/// </summary>
public static class Log
{
    private static readonly HashSet<string> s_reported = new(StringComparer.Ordinal);

    /// <summary>Logs <paramref name="ex"/> as an error the first time <paramref name="key"/> is seen.</summary>
    public static void Once(string key, Exception ex)
    {
        if (!s_reported.Add(key ?? string.Empty))
            return;

        Error($"[{key}] {ex}");
    }

    public static void Info(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogInfo(msg);
        else Debug.Log($"[{Constants.Name}] {msg}");
    }

    public static void Warn(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogWarning(msg);
        else Debug.LogWarning($"[{Constants.Name}] {msg}");
    }

    public static void Error(string msg)
    {
        if (Plugin.Log != null) Plugin.Log.LogError(msg);
        else Debug.LogError($"[{Constants.Name}] {msg}");
    }
}
