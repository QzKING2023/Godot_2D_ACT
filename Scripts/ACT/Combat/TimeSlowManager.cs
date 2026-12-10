using System;
using Godot;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Input;

namespace ACTSpike.ACT.Combat;

/// <summary>
/// Owns the time-slow resource bar and Engine.TimeScale.
/// Hold Q / Xbox LB to activate; drains per real second while active,
/// regenerates while inactive, force-stops at zero.
/// Real delta is derived from msec timestamps so it is immune to TimeScale.
/// </summary>
public partial class TimeSlowManager : Node
{
    public TimeSlowConfig Config { get; set; } = new();
    public float Resource { get; private set; }
    public bool Active { get; private set; }
    public bool IsCinematicSlowActive => _cinematicStartedMsec is { } start &&
        CombatClock.UnscaledNowMsec - start < _cinematicHoldMsec + _cinematicRampOutMsec;
    public float CurrentCinematicScale => ComputeCinematicScale(CombatClock.UnscaledNowMsec);

    public event Action<string>? StateChanged;
    public event Action<bool>? ActiveChanged;

    private ulong? _lastMsec;
    private bool _activationArmed = true;
    private ulong? _cinematicStartedMsec;
    private float _cinematicScale;
    private double _cinematicHoldMsec;
    private double _cinematicRampOutMsec;

    public static void EnsureNormalScale()
    {
        CombatClock.Sync();
        Engine.TimeScale = 1.0;
    }

    public override void _Ready()
    {
        Resource = Config.MaxResource;
        CombatClock.Sync();
        Engine.TimeScale = 1.0;
    }

    public override void _Process(double delta)
    {
        if (IsInsideTree() && GetTree().Paused)
        {
            HandlePaused();
            return;
        }

        ulong nowMsec = CombatClock.UnscaledNowMsec;
        float realDt = _lastMsec is { } lastMsec ? (nowMsec - lastMsec) / 1000f : 0f;
        _lastMsec = nowMsec;

        bool keyHeld = ActInput.TimeSlowHeld();
        bool canActivate = keyHeld && _activationArmed && Resource >= Config.MinResourceToActivate;
        bool mustStop = Resource <= 0f;

        if (Active && mustStop)
        {
            _activationArmed = false;
            SetActive(false, "time slow ended: resource empty");
        }
        else if (Active && !keyHeld)
        {
            SetActive(false, "time slow ended: key released");
        }
        else if (!Active && canActivate)
        {
            SetActive(true, $"time slow started (x{Config.TimeScale:0.00})");
        }
        if (!keyHeld) _activationArmed = true; // re-arm after release

        if (Active)
        {
            Resource = Mathf.Max(0f, Resource - Config.DrainPerSecond * realDt);
            // Stop in the same tick that the resource reaches zero. This keeps
            // the exhaustion contract deterministic instead of leaving one
            // extra slowed frame until the next _Process call.
            if (Resource <= 0f)
            {
                _activationArmed = false;
                SetActive(false, "time slow ended: resource empty");
            }
        }
        else
            Resource = Mathf.Min(Config.MaxResource, Resource + Config.RegenPerSecond * realDt);

        ApplyEffectiveScale(nowMsec);
    }

    public void TriggerCinematicSlow(float scale, float holdSeconds, float rampOutSeconds = 0.20f)
    {
        if (!float.IsFinite(scale) || scale <= 0f || scale > 1f)
            throw new ArgumentOutOfRangeException(nameof(scale));
        if (!float.IsFinite(holdSeconds) || holdSeconds <= 0f)
            throw new ArgumentOutOfRangeException(nameof(holdSeconds));
        if (!float.IsFinite(rampOutSeconds) || rampOutSeconds < 0f)
            throw new ArgumentOutOfRangeException(nameof(rampOutSeconds));
        if (IsInsideTree() && GetTree().Paused)
            return;

        ulong nowMsec = CombatClock.UnscaledNowMsec;
        _cinematicStartedMsec = nowMsec;
        _cinematicScale = scale;
        _cinematicHoldMsec = holdSeconds * 1000.0;
        _cinematicRampOutMsec = rampOutSeconds * 1000.0;
        ApplyEffectiveScale(nowMsec);
    }

    public void ClearCinematicSlow()
    {
        _cinematicStartedMsec = null;
        ApplyEffectiveScale(CombatClock.UnscaledNowMsec);
    }

    private float ComputeCinematicScale(ulong nowMsec)
    {
        if (_cinematicStartedMsec is not { } start)
            return 1f;

        double elapsedMsec = nowMsec - start;
        if (elapsedMsec < _cinematicHoldMsec)
            return _cinematicScale;
        if (elapsedMsec >= _cinematicHoldMsec + _cinematicRampOutMsec)
            return 1f;

        float progress = (float)((elapsedMsec - _cinematicHoldMsec) / _cinematicRampOutMsec);
        return Mathf.Lerp(_cinematicScale, 1f, progress);
    }

    private void ApplyEffectiveScale(ulong nowMsec)
    {
        CombatClock.Sync();
        Engine.TimeScale = IsInsideTree() && GetTree().Paused
            ? 1.0
            : Math.Min(Active ? Config.TimeScale : 1.0, ComputeCinematicScale(nowMsec));
    }

    public void AddResource(float amount)
    {
        Resource = Mathf.Clamp(Resource + amount, 0f, Config.MaxResource);
    }

    public bool TrySpendSkillResource()
    {
        if (Resource < Config.SkillResourceCost)
            return false;
        AddResource(-Config.SkillResourceCost);
        return true;
    }

    public float ResourceFraction => Resource / Config.MaxResource;

    public void SetPaused(bool paused)
    {
        if (paused)
        {
            HandlePaused();
            return;
        }

        _lastMsec = null;
        ApplyEffectiveScale(CombatClock.UnscaledNowMsec);
    }

    public void Reset()
    {
        Resource = Config.MaxResource;
        _activationArmed = true;
        _lastMsec = null;
        _cinematicStartedMsec = null;
        CombatClock.Sync();
        Engine.TimeScale = 1.0;
        SetActive(false, "time resource reset");
    }

    public override void _Notification(int what)
    {
        if (what == NotificationPaused)
            HandlePaused();
        else if (what == NotificationUnpaused)
            _lastMsec = null;
    }

    public override void _ExitTree()
    {
        Active = false;
        _cinematicStartedMsec = null;
        CombatClock.Sync();
        Engine.TimeScale = 1.0; // never leak a slowed engine state
    }

    private void SetActive(bool next, string? stateMessage = null)
    {
        bool changed = Active != next;
        Active = next;
        if (changed)
            ActiveChanged?.Invoke(next);
        if (!string.IsNullOrEmpty(stateMessage))
            StateChanged?.Invoke(stateMessage);
    }

    private void HandlePaused()
    {
        _cinematicStartedMsec = null;
        CombatClock.Sync();
        Engine.TimeScale = 1.0;
        _lastMsec = null;
        if (Active)
            SetActive(false, "time slow ended: paused");
    }
}
