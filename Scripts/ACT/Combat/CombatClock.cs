using System;
using Godot;

namespace ACTSpike.ACT.Combat;

/// <summary>
/// Dual-track pausable combat clock anchored to monotonic milliseconds:
/// - UnscaledNow: freezes on PauseMenuOverlay pause, ignores Engine.TimeScale (player windows, wave timers, HUD banners).
/// - WorldNow: freezes on PauseMenuOverlay pause, scales by Engine.TimeScale (enemy telegraphs/attacks/posture and hazard fuses).
/// </summary>
public static class CombatClock
{
    private static bool _initialized;
    private static ulong _lastRawMsec;
    private static ulong _unscaledAccumMsec;
    private static double _worldAccumMsec;

    public static bool IsPaused { get; private set; }

    public static void Sync()
    {
        ulong raw = Time.GetTicksMsec();
        if (!_initialized)
        {
            _initialized = true;
            _lastRawMsec = raw;
            _unscaledAccumMsec = raw;
            _worldAccumMsec = raw;
            return;
        }

        if (raw <= _lastRawMsec)
            return;

        ulong delta = raw - _lastRawMsec;
        _lastRawMsec = raw;
        if (!IsPaused)
        {
            _unscaledAccumMsec += delta;
            _worldAccumMsec += delta * Math.Clamp(Engine.TimeScale, 0.0, 10.0);
        }
    }

    public static void SetPaused(bool paused)
    {
        Sync();
        IsPaused = paused;
    }

    public static ulong UnscaledNowMsec
    {
        get
        {
            Sync();
            return _unscaledAccumMsec;
        }
    }

    public static float UnscaledNowSeconds => UnscaledNowMsec / 1000f;

    public static ulong WorldNowMsec
    {
        get
        {
            Sync();
            return (ulong)_worldAccumMsec;
        }
    }

    public static float WorldNowSeconds => WorldNowMsec / 1000f;
}
