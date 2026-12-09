using System;
using BepInEx.Configuration;
using GorillaNetworking;
using Twisty.Config;
using UnityEngine;
using WeatherType = BetterDayNightManager.WeatherType;

namespace Twisty.Environment;

/// <summary>
/// Client-side forcing of time of day and weather on top of <see cref="BetterDayNightManager"/>.
///
/// Strategy (see research "ENV" section):
/// <list type="bullet">
/// <item>Time is forced with the game's own <c>SetTimeOfDay(idx, true)</c> (Static mode freezes <c>currentTime</c>,
/// so the game keeps re-deriving the same state every slice).</item>
/// <item>Weather is forced with <c>SetFixedWeather</c> (particles, rain audio, campfire) plus a uniform swap of
/// <c>weatherCycle</c> (lightmaps and sky read the cycle directly). <c>DayNightPatches</c> adds the rain sky in
/// Static mode.</item>
/// <item><see cref="Tick"/> is a watchdog: room joins, master RPCs, map trigger boxes and master switches reset the
/// manager; every frame we compare a few fields and re-apply only when something drifted.</item>
/// <item>Faithful restore: before forcing we snapshot the vanilla state, and while forcing we keep that snapshot up
/// to date with everything the game itself tries to set (drift detection here + intent-capture prefixes in
/// <c>DayNightPatches</c>). Turning a force off restores what the game would show now without the mod.</item>
/// </list>
/// Nothing here is networked; <c>DayNightPatches</c> also keeps our state from leaking through the vanilla
/// <c>OnPlayerJoined</c> rebroadcast.
/// </summary>
public static class EnvironmentController
{
    private const int FallbackSlotCount = BetterDayNightManager.TIME_OF_DAY_COUNT;
    private const float FailureBackoffSeconds = 5f;

    // UI labels for the vanilla 10-slot cycle (research ENV table). Index 10 ("lightning") is never forced.
    private static readonly string[] DefaultSlotNames =
    {
        "Night", "Sunrise", "Morning", "10am", "Noon", "3pm", "Sunset", "Dusk", "Night", "Late night",
    };

    // ---- persisted user intent -------------------------------------------------------------------------------
    private static bool _loaded;
    private static bool _forceTime;
    private static int _timeIndex = 4;
    private static bool _forceWeather;
    private static bool _rain;

    // ---- runtime binding ------------------------------------------------------------------------------------
    private static BetterDayNightManager? _bound;
    private static string[] _slotNames = DefaultSlotNames;
    private static float _suspendedUntil;
    private static bool _applying;

    // ---- time hold: snapshot of the vanilla (un-forced) state, kept current while forcing ---------------------
    private static bool _timeHeld;
    private static int _appliedIndex = -1;
    private static double _appliedTime;
    private static TimeSettings _vanillaSetting;
    private static int _vanillaLastSent = -1;
    private static double _vanillaTime;

    // ---- weather hold --------------------------------------------------------------------------------------
    private static bool _weatherHeld;
    private static WeatherType _appliedWeather;
    private static bool _vanillaOverride;
    private static WeatherType _vanillaOverrideType;
    private static WeatherType[]? _origCycle;   // the game's generated cycle while ours is installed
    private static WeatherType[]? _fakeCycle;   // reusable uniform cycle buffer

    // ---- change notification for UI ------------------------------------------------------------------------
    private static int _lastSeenSlot = int.MinValue;
    private static int _lastSeenRain = -1;

    public static event Action? Changed;

    // =========================================================================================================
    // Public API
    // =========================================================================================================

    public static bool Available => BetterDayNightManager.instance != null;

    public static int TimeSlotCount
    {
        get
        {
            var m = BetterDayNightManager.instance;
            if (m == null) return FallbackSlotCount;
            var range = m.timeOfDayRange;
            return range != null && range.Length > 0 ? range.Length : FallbackSlotCount;
        }
    }

    public static string TimeSlotName(int index)
    {
        var names = _slotNames;
        if ((uint)index < (uint)names.Length) return names[index];
        return (uint)index < (uint)DefaultSlotNames.Length ? DefaultSlotNames[index] : "Unknown";
    }

    public static bool ForceTime
    {
        get { EnsureLoaded(); return _forceTime; }
        set
        {
            EnsureLoaded();
            if (_forceTime == value) return;
            _forceTime = value;
            Persist(Settings.ForceTime, value);
            if (value) RunGuarded(ApplyNow, "env.forceTime.on");
            else RunGuarded(ReleaseTime, "env.forceTime.off");
            RaiseChanged();
        }
    }

    public static int TimeIndex
    {
        get { EnsureLoaded(); return Mathf.Clamp(_timeIndex, 0, TimeSlotCount - 1); }
        set
        {
            EnsureLoaded();
            int clamped = Mathf.Clamp(value, 0, TimeSlotCount - 1);
            if (_timeIndex == clamped) return;
            _timeIndex = clamped;
            Persist(Settings.ForcedTimeIndex, clamped);
            if (_forceTime) RunGuarded(ApplyNow, "env.timeIndex");
            RaiseChanged();
        }
    }

    public static bool ForceWeather
    {
        get { EnsureLoaded(); return _forceWeather; }
        set
        {
            EnsureLoaded();
            if (_forceWeather == value) return;
            _forceWeather = value;
            Persist(Settings.ForceWeather, value);
            if (value) RunGuarded(ApplyNow, "env.forceWeather.on");
            else RunGuarded(ReleaseWeather, "env.forceWeather.off");
            RaiseChanged();
        }
    }

    public static bool Rain
    {
        get { EnsureLoaded(); return _rain; }
        set
        {
            EnsureLoaded();
            if (_rain == value) return;
            _rain = value;
            Persist(Settings.ForcedRain, value);
            if (_forceWeather) RunGuarded(ApplyNow, "env.rain");
            RaiseChanged();
        }
    }

    /// <summary>Name of the slot the game is actually showing right now (forced or natural).</summary>
    public static string CurrentTimeLabel
    {
        get
        {
            var m = BetterDayNightManager.instance;
            if (m == null) return "Unknown";
            return TimeSlotName(m.currentTimeIndex);
        }
    }

    /// <summary>"Rain" when the game currently treats the weather as raining (particles/audio), otherwise "Clear".</summary>
    public static string CurrentWeatherLabel
    {
        get
        {
            var m = BetterDayNightManager.instance;
            return m != null && IsRaining(m) ? "Rain" : "Clear";
        }
    }

    /// <summary>Watchdog, called every frame by Plugin.Update. Cheap field compares; API calls only on drift.</summary>
    public static void Tick()
    {
        EnsureLoaded();
        if (Time.unscaledTime < _suspendedUntil) return;
        try
        {
            TickCore();
        }
        catch (Exception ex)
        {
            // Back off so a broken game member can't throw every frame.
            _suspendedUntil = Time.unscaledTime + FailureBackoffSeconds;
            Log.Once("env.tick", ex);
        }
    }

    /// <summary>Restore vanilla time and weather (plugin teardown). Does not change the persisted settings.</summary>
    public static void Shutdown()
    {
        RunGuarded(ReleaseTime, "env.shutdown.time");
        RunGuarded(ReleaseWeather, "env.shutdown.weather");
        _bound = null;
        _slotNames = DefaultSlotNames;
        Changed = null;
    }

    // =========================================================================================================
    // Hooks for DayNightPatches
    // =========================================================================================================

    /// <summary>True while any forced state is installed on the manager.</summary>
    internal static bool IsForcing => _timeHeld || _weatherHeld;

    /// <summary>True when the rain skybox must be shown even though the manager is in Static mode.</summary>
    internal static bool ForcingRainVisuals => _weatherHeld && _appliedWeather == WeatherType.Raining;

    /// <summary>
    /// Writes the remembered vanilla state into the manager (used around the vanilla OnPlayerJoined rebroadcast so a
    /// subscribed master keeps broadcasting exactly what it would without the mod, never our local override).
    /// Returns the forced values so <see cref="EndVanillaView"/> can put them back.
    /// </summary>
    internal static VanillaViewState BeginVanillaView(BetterDayNightManager m)
    {
        var state = new VanillaViewState
        {
            Active = true,
            Setting = m.currentSetting,
            LastSent = m.lastSentTimeIndex,
            Override = m.overrideWeather,
            OverrideType = m.overrideWeatherType,
        };
        if (!ReferenceEquals(m, _bound)) return state;
        if (_timeHeld)
        {
            m.currentSetting = _vanillaSetting;
            m.lastSentTimeIndex = _vanillaLastSent;
        }
        if (_weatherHeld)
        {
            m.overrideWeather = _vanillaOverride;
            m.overrideWeatherType = _vanillaOverrideType;
        }
        return state;
    }

    internal static void EndVanillaView(BetterDayNightManager m, in VanillaViewState state)
    {
        if (!state.Active) return;
        m.currentSetting = state.Setting;
        m.lastSentTimeIndex = state.LastSent;
        m.overrideWeather = state.Override;
        m.overrideWeatherType = state.OverrideType;
    }

    internal struct VanillaViewState
    {
        public bool Active;
        public TimeSettings Setting;
        public int LastSent;
        public bool Override;
        public WeatherType OverrideType;
    }

    // Intent capture: the game (room join, master RPC, trigger box, debug HUD) asked for a state while we are
    // forcing. Remember it as the vanilla state so releasing the force restores it exactly.

    internal static void NoteVanillaSetTime(BetterDayNightManager m, int timeIndex)
    {
        if (_applying || !_timeHeld || !ReferenceEquals(m, _bound)) return;
        _vanillaSetting = TimeSettings.Static;
        _vanillaLastSent = timeIndex;
        _vanillaTime = SlotStartSeconds(m, timeIndex);
    }

    internal static void NoteVanillaClearTime(BetterDayNightManager m)
    {
        if (_applying || !_timeHeld || !ReferenceEquals(m, _bound)) return;
        _vanillaSetting = TimeSettings.Normal;
        _vanillaLastSent = -1;
    }

    internal static void NoteVanillaSetWeather(BetterDayNightManager m, WeatherType weather)
    {
        if (_applying || !_weatherHeld || !ReferenceEquals(m, _bound)) return;
        _vanillaOverride = true;
        _vanillaOverrideType = weather;
    }

    internal static void NoteVanillaClearWeather(BetterDayNightManager m)
    {
        if (_applying || !_weatherHeld || !ReferenceEquals(m, _bound)) return;
        _vanillaOverride = false;
    }

    // =========================================================================================================
    // Core
    // =========================================================================================================

    // Kept separate from the try/catch callers: if a game member vanished in an update, the JIT error surfaces
    // when this method is compiled, i.e. inside the caller's try block.
    private static void TickCore()
    {
        var m = BetterDayNightManager.instance;
        if (m == null)
        {
            if (_bound is not null) Unbind();
            return;
        }
        if (!ReferenceEquals(m, _bound)) Bind(m);

        if (_forceTime) MaintainTime(m);
        if (_forceWeather) MaintainWeather(m);

        // Notify the UI when the visible slot / weather changes (forced or natural). Int compares only.
        int slot = m.currentTimeIndex;
        int rain = IsRaining(m) ? 1 : 0;
        if (slot != _lastSeenSlot || rain != _lastSeenRain)
        {
            _lastSeenSlot = slot;
            _lastSeenRain = rain;
            RaiseChanged();
        }
    }

    private static void ApplyNow()
    {
        _suspendedUntil = 0f; // explicit user action: retry immediately even after an earlier failure
        TickCore();
    }

    private static void Bind(BetterDayNightManager m)
    {
        // A new manager instance (scene reload) starts from vanilla state; anything held on the old one is gone.
        _bound = m;
        _timeHeld = false;
        _weatherHeld = false;
        _appliedIndex = -1;
        _origCycle = null;
        _slotNames = BuildSlotNames(m);
        _lastSeenSlot = int.MinValue;
        _lastSeenRain = -1;
    }

    private static void Unbind()
    {
        _bound = null;
        _timeHeld = false;
        _weatherHeld = false;
        _origCycle = null;
        _lastSeenSlot = int.MinValue;
        _lastSeenRain = -1;
        RaiseChanged();
    }

    private static void MaintainTime(BetterDayNightManager m)
    {
        var range = m.timeOfDayRange;
        if (range == null || range.Length == 0) return;
        int idx = Mathf.Clamp(_timeIndex, 0, range.Length - 1);

        // Never compare currentTimeIndex: GreyZone's override function can remap the index and that would cause a
        // re-apply loop. Setting + lastSentTimeIndex identify who owns the state; currentTime catches the one-shot
        // server-time sync in UpdateTimeOfDay (boot / OnEnable), which overwrites currentTime even in Static mode.
        bool oursIntact = m.currentSetting == TimeSettings.Static && m.lastSentTimeIndex == _appliedIndex;
        if (!_timeHeld)
        {
            CaptureVanillaTime(m);
            _timeHeld = true;
        }
        else if (!oursIntact)
        {
            // Something reset us without going through the captured API calls (e.g. a trigger box writes
            // currentSetting directly): whatever it left behind is the new vanilla state.
            CaptureVanillaTime(m);
        }

        if (m.currentSetting == TimeSettings.Static
            && m.lastSentTimeIndex == idx
            && idx == _appliedIndex
            && Math.Abs(m.currentTime - _appliedTime) < 1.0)
        {
            return;
        }

        _applying = true;
        try
        {
            m.SetTimeOfDay(idx, forceUpdate: true);
            _appliedIndex = idx;
            // SetTimeOfDay puts currentTime at the slot start. If the server-time sync ran inside this very call it
            // has already overwritten currentTime; the mismatch makes the next Tick re-apply exactly once more.
            _appliedTime = SlotStartSeconds(m, idx);
            RefreshMaps(m);
        }
        finally
        {
            _applying = false;
        }
    }

    private static void CaptureVanillaTime(BetterDayNightManager m)
    {
        _vanillaSetting = m.currentSetting;
        _vanillaLastSent = m.lastSentTimeIndex;
        _vanillaTime = m.currentTime;
    }

    private static void MaintainWeather(BetterDayNightManager m)
    {
        var want = _rain ? WeatherType.Raining : WeatherType.None;

        bool oursIntact = m.overrideWeather && m.overrideWeatherType == _appliedWeather;
        if (!_weatherHeld)
        {
            _vanillaOverride = m.overrideWeather;
            _vanillaOverrideType = m.overrideWeatherType;
            _weatherHeld = true;
            _appliedWeather = want;
        }
        else if (!oursIntact)
        {
            _vanillaOverride = m.overrideWeather;
            _vanillaOverrideType = m.overrideWeatherType;
        }

        bool refresh = false;
        _applying = true;
        try
        {
            // Particles, rain audio, campfire: CurrentWeather()/NextWeather() honour the override.
            if (!m.overrideWeather || m.overrideWeatherType != want)
            {
                m.SetFixedWeather(want);
                refresh = true;
            }
            _appliedWeather = want;

            // Lightmaps and sky read weatherCycle[from/toWeatherIndex] directly: install a uniform cycle of the
            // same length (indices stay valid, so the original can be put back untouched).
            var cycle = m.weatherCycle;
            if (cycle != null && cycle.Length > 0)
            {
                if (!ReferenceEquals(cycle, _fakeCycle))
                {
                    _origCycle = cycle; // first install, or OnEnable regenerated the cycle
                    if (_fakeCycle == null || _fakeCycle.Length != cycle.Length)
                        _fakeCycle = new WeatherType[cycle.Length];
                    Fill(_fakeCycle, want);
                    m.weatherCycle = _fakeCycle;
                    refresh = true;
                }
                else if (_fakeCycle![0] != want)
                {
                    Fill(_fakeCycle, want);
                    refresh = true;
                }
            }

            if (refresh) RefreshMaps(m);
        }
        finally
        {
            _applying = false;
        }
    }

    private static void ReleaseTime()
    {
        if (!_timeHeld) return;
        _timeHeld = false;
        _appliedIndex = -1;

        var m = BetterDayNightManager.instance;
        if (m == null || !ReferenceEquals(m, _bound)) return;

        _applying = true;
        try
        {
            var range = m.timeOfDayRange;
            int count = range?.Length ?? 0;
            if (_vanillaSetting == TimeSettings.Static)
            {
                if ((uint)_vanillaLastSent < (uint)count)
                {
                    // Room / trigger had a static slot: put it back exactly as the game sets it.
                    m.SetTimeOfDay(_vanillaLastSent, forceUpdate: true);
                }
                else
                {
                    m.currentSetting = TimeSettings.Static;
                    m.lastSentTimeIndex = _vanillaLastSent;
                    m.currentTime = _vanillaTime;
                    m.FindTimeOfDayIndex();
                    m.UpdateTimeOfDay(forceUpdate: true);
                }
            }
            else
            {
                m.ClearTimeOfDay();
                // While Static, currentWeatherIndex stopped advancing. Resync from server time exactly like boot
                // (only when the PlayFab time is known; the UTC fallback path assumes boot-time state).
                var computer = GorillaComputer.instance;
                if (computer != null && computer.startupMillis != 0L)
                {
                    m.computerInit = false;
                    m.lastIndex = 0;
                }
                m.UpdateTimeOfDay(forceUpdate: true);
            }
            RefreshMaps(m);
        }
        finally
        {
            _applying = false;
        }
    }

    private static void ReleaseWeather()
    {
        if (!_weatherHeld && _origCycle == null) return;
        bool wasHeld = _weatherHeld;
        _weatherHeld = false;
        var orig = _origCycle;
        _origCycle = null;

        var m = BetterDayNightManager.instance;
        if (m == null || !ReferenceEquals(m, _bound)) return;

        _applying = true;
        try
        {
            if (orig != null && _fakeCycle != null && ReferenceEquals(m.weatherCycle, _fakeCycle))
                m.weatherCycle = orig;

            if (wasHeld)
            {
                if (_vanillaOverride) m.SetFixedWeather(_vanillaOverrideType);
                else m.ClearFixedWeather();
            }
            RefreshMaps(m);
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Re-run ChangeMaps/ChangeLerps for the current slot so lightmaps and sky follow the new state.</summary>
    private static void RefreshMaps(BetterDayNightManager m)
    {
        // A lightning/flicker flash owns the maps right now and restores ChangeMaps(currentTimeIndex, ...) itself.
        if (m.animatingLightFlash != null) return;

        var range = m.timeOfDayRange;
        var cycle = m.weatherCycle;
        if (range == null || cycle == null || cycle.Length == 0) return;
        int n = range.Length;
        int from = m.currentTimeIndex;
        if ((uint)from >= (uint)n) return;
        int to = (from + 1) % n;
        if ((uint)m.currentWeatherIndex >= (uint)cycle.Length) return;
        if (!MapIndexValid(m, from) || !MapIndexValid(m, to)) return; // never index 10 ("lightning")

        m.ChangeMaps(from, to);
        m.ChangeLerps(m.currentLerp);
    }

    private static bool MapIndexValid(BetterDayNightManager m, int i)
    {
        return i >= 0
            && Has(m.dayNightSkyboxTextures, i)
            && Has(m.dayNightWeatherSkyboxTextures, i)
            && Has(m.cloudsDayNightSkyboxTextures, i)
            && Has(m.beachDayNightSkyboxTextures, i)
            && m.standardUnlitColor != null && i < m.standardUnlitColor.Length
            && m.standardUnlitColorWithPremadeColorDarker != null && i < m.standardUnlitColorWithPremadeColorDarker.Length
            && m.dayNightLightmapNames != null && i < m.dayNightLightmapNames.Length
            && m.dayNightWeatherLightmapNames != null && i < m.dayNightWeatherLightmapNames.Length;
    }

    private static bool Has(Texture2D[]? arr, int i) => arr != null && i < arr.Length;

    /// <summary>Same semantics as BetterDayNightManager.CurrentWeather(), without its out-of-range risk.</summary>
    private static bool IsRaining(BetterDayNightManager m)
    {
        if (m.overrideWeather) return m.overrideWeatherType == WeatherType.Raining;
        if (m.currentSetting == TimeSettings.Static) return false;
        var cycle = m.weatherCycle;
        int i = m.currentWeatherIndex;
        return cycle != null && (uint)i < (uint)cycle.Length && cycle[i] == WeatherType.Raining;
    }

    private static double SlotStartSeconds(BetterDayNightManager m, int index)
    {
        var range = m.timeOfDayRange;
        if (range == null) return 0.0;
        double hours = 0.0;
        for (int i = 0; i < index && i < range.Length; i++) hours += range[i];
        return hours * 3600.0;
    }

    private static string[] BuildSlotNames(BetterDayNightManager m)
    {
        var range = m.timeOfDayRange;
        int count = range != null && range.Length > 0 ? range.Length : FallbackSlotCount;
        if (count == DefaultSlotNames.Length) return DefaultSlotNames;

        // The game changed its slot layout: fall back to its lightmap names ("noon" -> "Noon").
        var names = new string[count];
        var lightmaps = m.dayNightLightmapNames;
        for (int i = 0; i < count; i++)
        {
            string? raw = lightmaps != null && i < lightmaps.Length ? lightmaps[i] : null;
            names[i] = string.IsNullOrEmpty(raw)
                ? "Slot " + i
                : char.ToUpperInvariant(raw![0]) + raw.Substring(1);
        }
        return names;
    }

    private static void Fill(WeatherType[] arr, WeatherType value)
    {
        for (int i = 0; i < arr.Length; i++) arr[i] = value;
    }

    // =========================================================================================================
    // Settings / plumbing
    // =========================================================================================================

    private static void EnsureLoaded()
    {
        if (_loaded) return;
        var forceTime = Settings.ForceTime;
        var timeIndex = Settings.ForcedTimeIndex;
        var forceWeather = Settings.ForceWeather;
        var rain = Settings.ForcedRain;
        if (forceTime == null || timeIndex == null || forceWeather == null || rain == null) return;

        _forceTime = forceTime.Value;
        _timeIndex = Mathf.Clamp(timeIndex.Value, 0, FallbackSlotCount - 1);
        _forceWeather = forceWeather.Value;
        _rain = rain.Value;
        _loaded = true;
    }

    private static void Persist<T>(ConfigEntry<T>? entry, T value)
    {
        if (entry == null) return;
        try
        {
            entry.Value = value;
        }
        catch (Exception ex)
        {
            Log.Once("env.persist", ex);
        }
    }

    private static void RunGuarded(Action action, string key)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log.Once(key, ex);
        }
    }

    private static void RaiseChanged()
    {
        var handler = Changed;
        if (handler == null) return;
        try
        {
            handler();
        }
        catch (Exception ex)
        {
            Log.Once("env.changed", ex);
        }
    }
}
