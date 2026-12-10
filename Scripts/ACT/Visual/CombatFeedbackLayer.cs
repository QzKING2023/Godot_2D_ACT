using System;
using System.Collections.Generic;
using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Player;

namespace ACTSpike.ACT.Visual;

/// <summary>
/// Global presentation feedback layer: geometric burst particles, shockwave rings,
/// subtle Camera2D.Offset shake, visual-only ~50ms hitstop (never touching Engine.TimeScale),
/// and fullscreen「时缓视觉场」CanvasLayer (Layer = 5, MouseFilter = Ignore).
/// </summary>
public partial class CombatFeedbackLayer : Node2D
{
    private enum ParticleShape { Diamond = 0, Shard = 1, Spark = 2 }

    private struct BurstParticle
    {
        public Vector2 Position;
        public Vector2 Velocity;
        public float Size;
        public float Age;
        public float MaxAge;
        public Color Tint;
        public ParticleShape Shape;
        public float UpwardDrift;
    }

    private struct RingPulse
    {
        public Vector2 Position;
        public float StartRadius;
        public float EndRadius;
        public float Age;
        public float MaxAge;
        public Color Tint;
        public float Width;
    }

    private struct ImpactFlare
    {
        public Vector2 Position;
        public float AxisLength;
        public float CrossLength;
        public float Rotation;
        public float Age;
        public float MaxAge;
        public Color Tint;
        public Color CoreTint;
    }

    private const float PostureCloseUpZoom = 1.38f;
    private const float PostureCloseUpDriftZoom = 1.42f;
    private const float PostureCloseUpZoomInSec = 0.11f;
    private const float PostureCloseUpHoldSec = 0.44f;
    private const float PostureCloseUpZoomOutSec = 0.24f;
    private const float PostureCloseUpSlowScale = 0.20f;
    private const float PostureCloseUpSlowHoldSec = 0.46f;
    private const float PostureCloseUpSlowRampOutSec = 0.22f;

    private static readonly Vector2[] ShardPoints =
    {
        new(0f, -1f),
        new(0.9f, 0.7f),
        new(-0.9f, 0.7f)
    };

    private static readonly Vector2[] StarBladePoints =
    {
        new(-1f, 0f),
        new(0f, -1f),
        new(1f, 0f),
        new(0f, 1f)
    };

    private readonly List<BurstParticle> _particles = new();
    private readonly List<RingPulse> _rings = new();
    private readonly List<ImpactFlare> _flares = new();
    private readonly Dictionary<EnemyController, float> _enemyHitstops = new();
    private readonly List<EnemyController> _expiredEnemyHitstops = new();
    private readonly RandomNumberGenerator _rng = new();

    private PlayerController? _player;
    private StageEnemyRoster? _roster;
    private StageEnemyRoster? _ownedRoster;
    private TimeSlowManager? _timeSlow;
    private Camera2D? _camera;
    private CanvasLayer? _timeSlowLayer;
    private TimeSlowOverlayControl? _timeSlowOverlay;

    private float _lastRealSec = -1f;
    private float _shakeIntensity;
    private float _playerHitstopRemainingSec;
    private float _timeSlowBlend;
    private Vector2 _baseCameraZoom = Vector2.One;
    private bool _postureCloseUpActive;
    private float _postureCloseUpElapsed;
    private float _postureCloseUpBlend;
    private float _postureCloseUpFlash;
    private Vector2 _postureCloseUpFocusWorld;
    private Vector2 _postureCloseUpFocusNormalized = new(0.5f, 0.55f);
    private EnemyController? _postureCloseUpEnemy;
    private bool _smokeMode;
    private bool _boundSignals;
    private bool _hadActiveEffects;
    private float _lastOverlayBlend;
    private float _lastOverlayCloseUpBlend;
    private float _lastOverlayCloseUpFlash;
    private Vector2 _lastOverlayCloseUpFocus = new(0.5f, 0.55f);

    public int ActiveParticleCount => _particles.Count;
    public int ActiveRingCount => _rings.Count;
    public int ActiveFlareCount => _flares.Count;
    internal int RedrawQueuedCount { get; private set; }
    internal int OverlayRedrawQueuedCount => _timeSlowOverlay?.RedrawQueuedCount ?? 0;
    public float ShakeIntensity => _shakeIntensity;
    public float TimeSlowBlend => _timeSlowBlend;
    public bool IsPostureCloseUpActive => _postureCloseUpActive;
    public float PostureCloseUpBlend => _postureCloseUpBlend;
    public bool IsHitstopActive => _playerHitstopRemainingSec > 0f || _enemyHitstops.Count > 0;
    public bool AllowVisualHitstopInSmoke { get; set; }
    public StageEnemyRoster? Roster => _roster;
    public CanvasLayer TimeSlowFieldLayer => EnsureTimeSlowOverlay();

    public bool IsEnemyHitstopActive(EnemyController enemy)
        => enemy is not null && _enemyHitstops.TryGetValue(enemy, out float remaining) && remaining > 0f;

    public static CombatFeedbackLayer AttachRoster(
        Node2D stage,
        PlayerController player,
        StageEnemyRoster roster,
        TimeSlowManager timeSlow,
        Camera2D camera)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(roster);
        ArgumentNullException.ThrowIfNull(timeSlow);
        ArgumentNullException.ThrowIfNull(camera);

        var layer = new CombatFeedbackLayer { Name = "CombatFeedbackLayer" };
        layer.Initialize(player, roster, ownedRoster: null, timeSlow, camera);
        stage.AddChild(layer);
        return layer;
    }

    public static CombatFeedbackLayer Attach(
        Node2D stage,
        PlayerController player,
        EnemyController? enemy,
        TimeSlowManager timeSlow,
        Camera2D camera)
    {
        ArgumentNullException.ThrowIfNull(stage);
        ArgumentNullException.ThrowIfNull(player);
        ArgumentNullException.ThrowIfNull(timeSlow);
        ArgumentNullException.ThrowIfNull(camera);

        var layer = new CombatFeedbackLayer { Name = "CombatFeedbackLayer" };
        var ownedRoster = new StageEnemyRoster { Name = "OwnedEnemyRoster" };
        ownedRoster.BindTimeSlow(timeSlow);
        if (enemy is not null)
            ownedRoster.Register(enemy);
        layer.AddChild(ownedRoster);
        layer.Initialize(player, ownedRoster, ownedRoster, timeSlow, camera);
        stage.AddChild(layer);
        return layer;
    }

    public override void _Ready()
    {
        ZIndex = 25;
        _rng.Randomize();
#if !EXPORTRELEASE
        _smokeMode = OS.GetEnvironment("ACT_SMOKE") == "1";
#else
        _smokeMode = false;
#endif
        EnsureTimeSlowOverlay();
        SubscribeSignals();
    }

    public override void _Process(double delta)
    {
        float nowReal = Time.GetTicksMsec() / 1000f;
        float realDt = _lastRealSec < 0f ? (float)delta : Mathf.Clamp(nowReal - _lastRealSec, 0f, 0.05f);
        _lastRealSec = nowReal;
        StepFeedback(realDt);
    }

    internal void StepFeedbackForSmoke(float realDt) => StepFeedback(realDt);

    private void StepFeedback(float realDt)
    {
        UpdateEnemyHitstops(realDt);

        if (_playerHitstopRemainingSec > 0f)
        {
            _playerHitstopRemainingSec = Mathf.Max(0f, _playerHitstopRemainingSec - realDt);
            if (_playerHitstopRemainingSec <= 0f)
                ApplyPlayerVisualFreeze(false);
        }
        else
        {
            UpdateParticlesAndRings(realDt);
        }

        UpdateCamera(realDt);
        UpdateTimeSlowField(realDt);

        bool hasActiveEffects = _particles.Count > 0 || _rings.Count > 0 || _flares.Count > 0;
        if (hasActiveEffects || _hadActiveEffects)
        {
            QueueRedraw();
            RedrawQueuedCount++;
            _hadActiveEffects = hasActiveEffects;
        }
    }

    public override void _Draw()
    {
        foreach (RingPulse ring in _rings)
        {
            float t = Mathf.Clamp(ring.Age / ring.MaxAge, 0f, 1f);
            float ease = 1f - MathF.Pow(1f - t, 3f);
            float rad = Mathf.Lerp(ring.StartRadius, ring.EndRadius, ease);
            Color col = ring.Tint with { A = ring.Tint.A * (1f - t) };
            DrawArc(ring.Position, rad, 0f, Mathf.Tau, 36, col, ring.Width * (1f - 0.5f * t), true);
        }

        foreach (ImpactFlare flare in _flares)
        {
            float t = Mathf.Clamp(flare.Age / flare.MaxAge, 0f, 1f);
            float pop = 1f - MathF.Pow(1f - Mathf.Min(1f, t * 3.5f), 3f);
            float fade = 1f - t;
            float axisLen = flare.AxisLength * pop;
            float crossLen = flare.CrossLength * pop;
            float halfThick = Mathf.Max(1.5f, 6.5f * fade);
            DrawStarBlade(flare.Position, axisLen, halfThick, flare.Rotation, flare.Tint with { A = flare.Tint.A * fade });
            DrawStarBlade(flare.Position, crossLen, halfThick * 0.8f, flare.Rotation + Mathf.Pi * 0.5f, flare.Tint with { A = flare.Tint.A * fade });
            DrawStarBlade(flare.Position, axisLen * 0.55f, halfThick * 0.45f, flare.Rotation, flare.CoreTint with { A = flare.CoreTint.A * fade });
            DrawStarBlade(flare.Position, crossLen * 0.55f, halfThick * 0.40f, flare.Rotation + Mathf.Pi * 0.5f, flare.CoreTint with { A = flare.CoreTint.A * fade });
        }

        foreach (BurstParticle particle in _particles)
        {
            float t = Mathf.Clamp(particle.Age / particle.MaxAge, 0f, 1f);
            float size = particle.Size * (1f - 0.65f * t);
            Color col = particle.Tint with { A = particle.Tint.A * (1f - t) };
            switch (particle.Shape)
            {
                case ParticleShape.Spark:
                {
                    Vector2 dir = particle.Velocity.LengthSquared() > 1f
                        ? particle.Velocity.Normalized()
                        : Vector2.Right;
                    DrawLine(particle.Position - dir * size * 2.2f,
                        particle.Position + dir * size * 2.2f, col, 2.2f, true);
                    break;
                }
                case ParticleShape.Shard:
                {
                    GeometricDraw.FillTransformedPolygon(this, ShardPoints, col, particle.Position, size, size);
                    break;
                }
                default:
                    GeometricDraw.Diamond(this, particle.Position, size, size, col);
                    break;
            }
        }
    }

    public override void _ExitTree()
    {
        Cleanup();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            Cleanup();
        base.Dispose(disposing);
    }

    private void Initialize(
        PlayerController player,
        StageEnemyRoster roster,
        StageEnemyRoster? ownedRoster,
        TimeSlowManager timeSlow,
        Camera2D camera)
    {
        _player = player;
        _roster = roster;
        _ownedRoster = ownedRoster;
        _timeSlow = timeSlow;
        _camera = camera;
#if !EXPORTRELEASE
        _smokeMode = OS.GetEnvironment("ACT_SMOKE") == "1";
#else
        _smokeMode = false;
#endif

        player.Visual?.BindTimeSlow(timeSlow);
        roster.BindTimeSlow(timeSlow);
        EnsureTimeSlowOverlay();
    }

    private CanvasLayer EnsureTimeSlowOverlay()
    {
        if (_timeSlowLayer is not null && GodotObject.IsInstanceValid(_timeSlowLayer))
            return _timeSlowLayer;

        _timeSlowLayer = new CanvasLayer
        {
            Name = "TimeSlowFieldLayer",
            Layer = 5
        };
        _timeSlowOverlay = new TimeSlowOverlayControl
        {
            Name = "TimeSlowFieldOverlay",
            MouseFilter = Control.MouseFilterEnum.Ignore,
            Size = new Vector2(1280f, 720f)
        };
        _timeSlowOverlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        _timeSlowLayer.AddChild(_timeSlowOverlay);
        AddChild(_timeSlowLayer);
        _lastOverlayBlend = 0f;
        _lastOverlayCloseUpBlend = 0f;
        _lastOverlayCloseUpFlash = 0f;
        _lastOverlayCloseUpFocus = new Vector2(0.5f, 0.55f);
        return _timeSlowLayer;
    }

    private void SubscribeSignals()
    {
        if (_boundSignals) return;
        _boundSignals = true;

        if (_player is not null)
        {
            _player.AttackStarted += OnPlayerAttackStarted;
            _player.AttackLanded += OnPlayerAttackLanded;
            _player.PosturePunished += OnPosturePunished;
            _player.DodgeStarted += OnPlayerDodgeStarted;
            _player.DefenseResolved += OnPlayerDefenseResolved;
            _player.Landed += OnPlayerLanded;
        }

        if (_roster is not null)
        {
            _roster.EnemyStrikeActivated += OnRosterEnemyStrikeActivated;
            _roster.EnemyDamaged += OnRosterEnemyDamaged;
            _roster.EnemyShieldDeflected += OnRosterEnemyShieldDeflected;
            _roster.EnemyBladeCounterDeflected += OnRosterEnemyBladeCounterDeflected;
            _roster.EnemyShieldBroken += OnRosterEnemyShieldBroken;
            _roster.EnemyOverloadPulseTriggered += OnRosterEnemyOverloadPulseTriggered;
            _roster.EnemyPostureReduced += OnRosterEnemyPostureReduced;
            _roster.EnemyPostureBreakChanged += OnRosterEnemyPostureBreakChanged;
            _roster.EnemyUnregistered += OnRosterEnemyUnregistered;
        }
    }

    private void Cleanup()
    {
        ClearAllVisualFreezes();
        EndPostureCloseUp(clearSlow: true);

        if (_camera is not null && GodotObject.IsInstanceValid(_camera))
        {
            _camera.Zoom = _baseCameraZoom;
            _camera.Offset = Vector2.Zero;
        }

        if (_boundSignals)
        {
            _boundSignals = false;
            if (_player is not null && GodotObject.IsInstanceValid(_player))
            {
                _player.AttackStarted -= OnPlayerAttackStarted;
                _player.AttackLanded -= OnPlayerAttackLanded;
                _player.PosturePunished -= OnPosturePunished;
                _player.DodgeStarted -= OnPlayerDodgeStarted;
                _player.DefenseResolved -= OnPlayerDefenseResolved;
                _player.Landed -= OnPlayerLanded;
            }
            if (_roster is not null && GodotObject.IsInstanceValid(_roster))
            {
                _roster.EnemyStrikeActivated -= OnRosterEnemyStrikeActivated;
                _roster.EnemyDamaged -= OnRosterEnemyDamaged;
                _roster.EnemyShieldDeflected -= OnRosterEnemyShieldDeflected;
                _roster.EnemyBladeCounterDeflected -= OnRosterEnemyBladeCounterDeflected;
                _roster.EnemyShieldBroken -= OnRosterEnemyShieldBroken;
                _roster.EnemyOverloadPulseTriggered -= OnRosterEnemyOverloadPulseTriggered;
                _roster.EnemyPostureReduced -= OnRosterEnemyPostureReduced;
                _roster.EnemyPostureBreakChanged -= OnRosterEnemyPostureBreakChanged;
                _roster.EnemyUnregistered -= OnRosterEnemyUnregistered;
            }
        }

        if (_ownedRoster is not null && GodotObject.IsInstanceValid(_ownedRoster))
            _ownedRoster.Clear();
    }

    private void UpdateTimeSlowField(float realDt)
    {
        float target = _timeSlow is { Active: true } ? 1f : 0f;
        _timeSlowBlend = Mathf.MoveToward(_timeSlowBlend, target, realDt * 6f);

        if (_timeSlowOverlay is null || !GodotObject.IsInstanceValid(_timeSlowOverlay))
            return;

        const float epsilon = 0.0005f;
        bool changed =
            Mathf.Abs(_timeSlowBlend - _lastOverlayBlend) > epsilon ||
            (_timeSlowBlend == 0f && _lastOverlayBlend != 0f) ||
            Mathf.Abs(_postureCloseUpBlend - _lastOverlayCloseUpBlend) > epsilon ||
            (_postureCloseUpBlend == 0f && _lastOverlayCloseUpBlend != 0f) ||
            Mathf.Abs(_postureCloseUpFlash - _lastOverlayCloseUpFlash) > epsilon ||
            (_postureCloseUpFlash == 0f && _lastOverlayCloseUpFlash != 0f) ||
            Mathf.Abs(_postureCloseUpFocusNormalized.X - _lastOverlayCloseUpFocus.X) > epsilon ||
            Mathf.Abs(_postureCloseUpFocusNormalized.Y - _lastOverlayCloseUpFocus.Y) > epsilon;

        if (!changed)
            return;

        _lastOverlayBlend = _timeSlowBlend;
        _lastOverlayCloseUpBlend = _postureCloseUpBlend;
        _lastOverlayCloseUpFlash = _postureCloseUpFlash;
        _lastOverlayCloseUpFocus = _postureCloseUpFocusNormalized;

        _timeSlowOverlay.Blend = _timeSlowBlend;
        _timeSlowOverlay.CloseUpBlend = _postureCloseUpBlend;
        _timeSlowOverlay.CloseUpFlash = _postureCloseUpFlash;
        _timeSlowOverlay.CloseUpFocusNormalized = _postureCloseUpFocusNormalized;
        _timeSlowOverlay.RequestRedraw();
    }

    private void UpdateParticlesAndRings(float realDt)
    {
        for (int i = _particles.Count - 1; i >= 0; i--)
        {
            BurstParticle p = _particles[i];
            p.Age += realDt;
            if (p.Age >= p.MaxAge)
            {
                _particles.RemoveAt(i);
                continue;
            }
            p.Position += (p.Velocity + new Vector2(0f, p.UpwardDrift)) * realDt;
            p.Velocity *= Mathf.Max(0f, 1f - 3.5f * realDt);
            _particles[i] = p;
        }

        for (int i = _rings.Count - 1; i >= 0; i--)
        {
            RingPulse r = _rings[i];
            r.Age += realDt;
            if (r.Age >= r.MaxAge)
                _rings.RemoveAt(i);
            else
                _rings[i] = r;
        }

        for (int i = _flares.Count - 1; i >= 0; i--)
        {
            ImpactFlare f = _flares[i];
            f.Age += realDt;
            if (f.Age >= f.MaxAge)
                _flares.RemoveAt(i);
            else
                _flares[i] = f;
        }
    }

    private void UpdateCamera(float realDt)
    {
        if (_camera is null || !GodotObject.IsInstanceValid(_camera))
            return;

        Vector2 shakeOffset = Vector2.Zero;
        if (_shakeIntensity > 0.1f)
        {
            float shakeScale = _postureCloseUpActive ? 0.55f : 1f;
            float mag = _shakeIntensity * shakeScale;
            shakeOffset = new Vector2(
                _rng.RandfRange(-mag, mag),
                _rng.RandfRange(-mag, mag));
            if (_playerHitstopRemainingSec <= 0f)
                _shakeIntensity = Mathf.MoveToward(_shakeIntensity, 0f, realDt * 42f);
        }
        else
        {
            _shakeIntensity = 0f;
        }

        if (!_postureCloseUpActive)
        {
            _postureCloseUpBlend = 0f;
            _postureCloseUpFlash = 0f;
            _camera.Offset = shakeOffset;
            return;
        }

        if (_postureCloseUpEnemy is not null &&
            (!GodotObject.IsInstanceValid(_postureCloseUpEnemy) || _postureCloseUpEnemy.IsDefeated))
        {
            EndPostureCloseUp(clearSlow: true);
            _camera.Offset = shakeOffset;
            return;
        }

        _postureCloseUpElapsed += realDt;
        const float holdEnd = PostureCloseUpZoomInSec + PostureCloseUpHoldSec;
        const float totalDuration = holdEnd + PostureCloseUpZoomOutSec;

        if (_postureCloseUpElapsed >= totalDuration)
        {
            EndPostureCloseUp(clearSlow: false);
            _camera.Offset = shakeOffset;
            return;
        }

        float blend;
        float zoomFactor;
        if (_postureCloseUpElapsed < PostureCloseUpZoomInSec)
        {
            float t = _postureCloseUpElapsed / PostureCloseUpZoomInSec;
            blend = 1f - MathF.Pow(1f - t, 3f);
            zoomFactor = Mathf.Lerp(1f, PostureCloseUpZoom, blend);
        }
        else if (_postureCloseUpElapsed < holdEnd)
        {
            float t = (_postureCloseUpElapsed - PostureCloseUpZoomInSec) / PostureCloseUpHoldSec;
            blend = 1f;
            zoomFactor = Mathf.Lerp(PostureCloseUpZoom, PostureCloseUpDriftZoom, t);
        }
        else
        {
            float t = (_postureCloseUpElapsed - holdEnd) / PostureCloseUpZoomOutSec;
            float smooth = t * t * (3f - 2f * t);
            blend = 1f - smooth;
            zoomFactor = Mathf.Lerp(PostureCloseUpDriftZoom, 1f, smooth);
        }

        _postureCloseUpBlend = blend;
        _postureCloseUpFlash = _postureCloseUpElapsed < 0.14f
            ? Mathf.Clamp(1f - _postureCloseUpElapsed / 0.14f, 0f, 1f)
            : 0f;

        Vector2 focusWorld = _postureCloseUpFocusWorld;
        if (_postureCloseUpEnemy is not null && GodotObject.IsInstanceValid(_postureCloseUpEnemy))
        {
            focusWorld = _postureCloseUpEnemy.GlobalPosition + new Vector2(0f, -20f);
            if (_player is not null && GodotObject.IsInstanceValid(_player))
                focusWorld = focusWorld.Lerp(_player.GlobalPosition + new Vector2(0f, -12f), 0.16f);
        }

        Vector2 vp = GetViewportRect().Size;
        if (vp.X <= 1f || vp.Y <= 1f)
            vp = new Vector2(1280f, 720f);

        bool hasFiniteXLimits = _camera.LimitLeft > -100000 && _camera.LimitRight < 100000 && _camera.LimitRight > _camera.LimitLeft;
        bool hasFiniteYLimits = _camera.LimitTop > -100000 && _camera.LimitBottom < 100000 && _camera.LimitBottom > _camera.LimitTop;
        float minX = hasFiniteXLimits ? _camera.LimitLeft : 0f;
        float maxX = hasFiniteXLimits ? _camera.LimitRight : vp.X;
        float minY = hasFiniteYLimits ? _camera.LimitTop : 0f;
        float maxY = hasFiniteYLimits ? _camera.LimitBottom : vp.Y;

        float baseHalfW = vp.X * 0.5f / Mathf.Max(0.1f, _baseCameraZoom.X);
        float baseHalfH = vp.Y * 0.5f / Mathf.Max(0.1f, _baseCameraZoom.Y);
        Vector2 baseCenter = new(
            Mathf.Clamp(_camera.GlobalPosition.X, minX + baseHalfW, Mathf.Max(minX + baseHalfW, maxX - baseHalfW)),
            Mathf.Clamp(_camera.GlobalPosition.Y, minY + baseHalfH, Mathf.Max(minY + baseHalfH, maxY - baseHalfH)));

        float zoomedHalfW = vp.X * 0.5f / Mathf.Max(0.1f, _baseCameraZoom.X * zoomFactor);
        float zoomedHalfH = vp.Y * 0.5f / Mathf.Max(0.1f, _baseCameraZoom.Y * zoomFactor);
        Vector2 clampedTarget = new(
            Mathf.Clamp(focusWorld.X, minX + zoomedHalfW, Mathf.Max(minX + zoomedHalfW, maxX - zoomedHalfW)),
            Mathf.Clamp(focusWorld.Y, minY + zoomedHalfH, Mathf.Max(minY + zoomedHalfH, maxY - zoomedHalfH)));

        Vector2 panOffset = (clampedTarget - baseCenter) * blend;
        Vector2 currentCenter = baseCenter + panOffset;
        _postureCloseUpFocusNormalized = new Vector2(
            Mathf.Clamp(0.5f + (focusWorld.X - currentCenter.X) * zoomFactor / vp.X, 0.12f, 0.88f),
            Mathf.Clamp(0.5f + (focusWorld.Y - currentCenter.Y) * zoomFactor / vp.Y, 0.16f, 0.84f));

        _camera.Zoom = _baseCameraZoom * zoomFactor;
        _camera.Offset = panOffset + shakeOffset;
    }

    private void StartPostureCloseUp(EnemyController enemy, Vector2 focusPosition)
    {
        if (!_postureCloseUpActive && _camera is not null && GodotObject.IsInstanceValid(_camera))
            _baseCameraZoom = _camera.Zoom;

        _postureCloseUpEnemy = enemy;
        _postureCloseUpFocusWorld = focusPosition + new Vector2(0f, -20f);
        _postureCloseUpElapsed = 0f;
        _postureCloseUpBlend = 0f;
        _postureCloseUpFlash = 1f;
        _postureCloseUpActive = true;

        if (_timeSlow is not null && GodotObject.IsInstanceValid(_timeSlow))
            _timeSlow.TriggerCinematicSlow(PostureCloseUpSlowScale, PostureCloseUpSlowHoldSec, PostureCloseUpSlowRampOutSec);
    }

    private void EndPostureCloseUp(bool clearSlow)
    {
        if (!_postureCloseUpActive && _postureCloseUpEnemy is null)
            return;

        _postureCloseUpActive = false;
        _postureCloseUpElapsed = 0f;
        _postureCloseUpBlend = 0f;
        _postureCloseUpFlash = 0f;
        _postureCloseUpEnemy = null;

        if (_camera is not null && GodotObject.IsInstanceValid(_camera))
            _camera.Zoom = _baseCameraZoom;

        if (clearSlow && _timeSlow is not null && GodotObject.IsInstanceValid(_timeSlow))
            _timeSlow.ClearCinematicSlow();
    }

    private void DrawStarBlade(Vector2 origin, float length, float halfWidth, float rotation, Color color)
    {
        if (length <= 1f || color.A <= 0.01f) return;
        GeometricDraw.FillTransformedPolygon(this, StarBladePoints, color, origin, length, halfWidth, rotation);
    }

    private bool HitstopEnabled => !_smokeMode || AllowVisualHitstopInSmoke;

    private void TriggerShake(float intensity)
    {
        _shakeIntensity = Mathf.Max(_shakeIntensity, intensity);
    }

    private void TriggerPlayerHitstop(float durationSeconds)
    {
        // Visual-only freeze (~50ms); never touch Engine.TimeScale and auto-skip in ACT_SMOKE=1 unless enabled for a probe.
        if (!HitstopEnabled) return;
        _playerHitstopRemainingSec = Mathf.Max(_playerHitstopRemainingSec, durationSeconds);
        ApplyPlayerVisualFreeze(true);
    }

    private void TriggerEnemyHitstop(EnemyController enemy, float durationSeconds)
    {
        // Per-enemy visual-only freeze; never touches Engine.TimeScale or unrelated enemies.
        if (!HitstopEnabled || !GodotObject.IsInstanceValid(enemy)) return;
        _enemyHitstops[enemy] = _enemyHitstops.TryGetValue(enemy, out float current)
            ? Mathf.Max(current, durationSeconds)
            : durationSeconds;
        enemy.SetVisualFreeze(true);
    }

    private void UpdateEnemyHitstops(float realDt)
    {
        if (_enemyHitstops.Count == 0) return;

        _expiredEnemyHitstops.Clear();
        foreach (KeyValuePair<EnemyController, float> pair in _enemyHitstops)
        {
            EnemyController enemy = pair.Key;
            float next = pair.Value - realDt;
            if (!GodotObject.IsInstanceValid(enemy) || next <= 0f)
                _expiredEnemyHitstops.Add(enemy);
            else
                _enemyHitstops[enemy] = next;
        }

        for (int i = 0; i < _expiredEnemyHitstops.Count; i++)
        {
            EnemyController enemy = _expiredEnemyHitstops[i];
            _enemyHitstops.Remove(enemy);
            if (GodotObject.IsInstanceValid(enemy))
                enemy.SetVisualFreeze(false);
        }
        _expiredEnemyHitstops.Clear();
    }

    private void ApplyPlayerVisualFreeze(bool frozen)
    {
        if (_player is not null && GodotObject.IsInstanceValid(_player))
            _player.Visual?.SetVisualFreeze(frozen);
    }

    private void ClearAllVisualFreezes()
    {
        _playerHitstopRemainingSec = 0f;
        ApplyPlayerVisualFreeze(false);

        if (_enemyHitstops.Count > 0)
        {
            foreach (EnemyController enemy in _enemyHitstops.Keys)
            {
                if (GodotObject.IsInstanceValid(enemy))
                    enemy.SetVisualFreeze(false);
            }
            _enemyHitstops.Clear();
        }
    }

    private void SpawnBurst(
        Vector2 origin,
        int count,
        Color tint,
        float maxSpeed,
        ParticleShape shape,
        float minSize = 4f,
        float maxSize = 9f,
        float minLifetime = 0.18f,
        float maxLifetime = 0.38f,
        float upwardDrift = 0f)
    {
        for (int i = 0; i < count; i++)
        {
            float angle = _rng.RandfRange(0f, Mathf.Tau);
            float speed = _rng.RandfRange(maxSpeed * 0.35f, maxSpeed);
            _particles.Add(new BurstParticle
            {
                Position = origin,
                Velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * speed,
                Size = _rng.RandfRange(minSize, maxSize),
                Age = 0f,
                MaxAge = _rng.RandfRange(minLifetime, maxLifetime),
                Tint = tint,
                Shape = shape,
                UpwardDrift = upwardDrift
            });
        }
    }

    private void SpawnDirectionalBurst(
        Vector2 origin,
        Vector2 baseDirection,
        float spreadRadians,
        int count,
        Color tint,
        float maxSpeed,
        ParticleShape shape,
        float minLifetime = 0.20f,
        float maxLifetime = 0.40f)
    {
        float baseAngle = baseDirection.LengthSquared() > 0.001f ? baseDirection.Angle() : 0f;
        for (int i = 0; i < count; i++)
        {
            float angle = baseAngle + _rng.RandfRange(-spreadRadians, spreadRadians);
            float speed = _rng.RandfRange(maxSpeed * 0.45f, maxSpeed);
            _particles.Add(new BurstParticle
            {
                Position = origin,
                Velocity = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * speed,
                Size = _rng.RandfRange(4.5f, 8.5f),
                Age = 0f,
                MaxAge = _rng.RandfRange(minLifetime, maxLifetime),
                Tint = tint,
                Shape = shape
            });
        }
    }

    private void SpawnFlare(Vector2 origin, float axisLength, float crossLength, float rotation, float durationSeconds, Color tint, Color coreTint)
    {
        _flares.Add(new ImpactFlare
        {
            Position = origin,
            AxisLength = axisLength,
            CrossLength = crossLength,
            Rotation = rotation,
            Age = 0f,
            MaxAge = durationSeconds,
            Tint = tint,
            CoreTint = coreTint
        });
    }

    private void SpawnRing(Vector2 origin, float startRadius, float endRadius, float durationSeconds, Color tint, float width)
    {
        _rings.Add(new RingPulse
        {
            Position = origin,
            StartRadius = startRadius,
            EndRadius = endRadius,
            Age = 0f,
            MaxAge = durationSeconds,
            Tint = tint,
            Width = width
        });
    }

    private void OnPlayerAttackStarted(PlayerAttackCue cue)
    {
        Vector2 dir = cue.Direction.LengthSquared() > 0.01f
            ? cue.Direction.Normalized()
            : new Vector2(_player?.Facing ?? 1, 0f);
        bool finisher = cue.ComboStep == 3;
        Vector2 sweep = new(dir.X, cue.ComboStep == 2 ? 0.5f : -0.5f);
        SpawnDirectionalBurst(cue.Origin + dir * 36f, sweep.Normalized(), 0.8f,
            finisher ? 14 : 8, RuinGeometryPalette.PlayerBlade, finisher ? 350f : 240f, ParticleShape.Spark);
    }

    private void OnPlayerAttackLanded(PlayerHitCue cue)
    {
        TriggerPlayerHitstop(0.05f);
        TriggerShake(cue.IsSkill ? 7f : 5f);
        SpawnRing(cue.HitPosition, 10f, cue.IsSkill ? 78f : 62f, 0.24f, RuinGeometryPalette.PlayerBlade, 3.5f);
        SpawnBurst(cue.HitPosition, 6, Colors.White, 240f, ParticleShape.Spark);
    }

    private void OnPosturePunished(PosturePunishCue cue)
    {
        TriggerPlayerHitstop(0.10f);
        TriggerShake(16f);
        SpawnRing(cue.Position, 18f, 146f, 0.34f, RuinGeometryPalette.SlashOuterGold, 6f);
        SpawnRing(cue.Position, 7f, 98f, 0.24f, RuinGeometryPalette.SlashInnerGold, 3f);
        SpawnBurst(cue.Position, 26, RuinGeometryPalette.SlashOuterGold, 580f, ParticleShape.Spark);
        SpawnBurst(cue.Position, 14, RuinGeometryPalette.SlashInnerGold, 430f, ParticleShape.Diamond);
    }

    private void OnPlayerDodgeStarted(PlayerDodgeCue cue)
    {
        SpawnRing(cue.Origin, 10f, 44f, 0.22f, RuinGeometryPalette.DodgeTeal, 2.5f);
    }

    private void OnPlayerLanded(Vector2 pos)
    {
        SpawnBurst(pos + new Vector2(0f, 22f), 5, RuinGeometryPalette.PlatformTopLit, 110f, ParticleShape.Diamond);
    }

    private void OnPlayerDefenseResolved(PlayerDefenseCue cue)
    {
        int facing = _player?.Facing ?? 1;
        switch (cue.Result)
        {
            case DefenseResult.PerfectBlocked:
            {
                TriggerPlayerHitstop(0.055f);
                TriggerShake(9f);
                Vector2 blockPos = cue.Position + new Vector2(facing * 22f, -4f);
                SpawnFlare(blockPos, 66f, 44f, 0.25f * facing, 0.28f, RuinGeometryPalette.TelegraphNormal, Colors.White);
                SpawnRing(blockPos, 10f, 76f, 0.22f, Colors.White, 5.5f);
                SpawnRing(blockPos, 14f, 124f, 0.38f, RuinGeometryPalette.TelegraphNormal, 5f);
                SpawnBurst(blockPos, 16, RuinGeometryPalette.PlayerBlade, 380f, ParticleShape.Diamond, 5f, 10f, 0.24f, 0.44f);
                SpawnBurst(blockPos, 14, Colors.White, 500f, ParticleShape.Spark, 5f, 9f, 0.18f, 0.34f);
                SpawnBurst(blockPos, 8, RuinGeometryPalette.TelegraphNormal, 280f, ParticleShape.Shard, 4f, 8f, 0.28f, 0.48f);
                if (cue.ProjectileReflected)
                {
                    SpawnFlare(blockPos, 54f, 34f, -0.35f * facing, 0.26f, RuinGeometryPalette.PlayerShieldEdge, Colors.White);
                    SpawnRing(blockPos, 12f, 98f, 0.30f, RuinGeometryPalette.PlayerShieldEdge, 3.5f);
                    SpawnDirectionalBurst(blockPos, new Vector2(facing, 0f), 0.55f, 10, RuinGeometryPalette.PlayerShieldEdge, 460f, ParticleShape.Spark);
                }
                else if (cue.IsBladeClash)
                {
                    SpawnDirectionalBurst(blockPos, new Vector2(0f, -1f), 0.75f, 10, RuinGeometryPalette.SlashOuterGold, 440f, ParticleShape.Spark);
                }
                break;
            }
            case DefenseResult.PerfectDodged:
            {
                TriggerPlayerHitstop(0.045f);
                TriggerShake(6f);
                Vector2 dodgePos = cue.Position + new Vector2(0f, -4f);
                SpawnFlare(dodgePos, 58f, 30f, -0.22f * facing, 0.24f, RuinGeometryPalette.DodgeTeal, Colors.White);
                SpawnRing(dodgePos, 10f, 68f, 0.22f, Colors.White with { A = 0.92f }, 4.5f);
                SpawnRing(dodgePos, 14f, 114f, 0.36f, RuinGeometryPalette.DodgeTeal, 4.5f);
                SpawnRing(dodgePos, 8f, 58f, 0.30f, RuinGeometryPalette.HudTime, 2.8f);
                SpawnDirectionalBurst(dodgePos, new Vector2(-facing, -0.15f), 0.95f, 18, RuinGeometryPalette.DodgeTeal, 420f, ParticleShape.Spark, 0.20f, 0.38f);
                SpawnBurst(dodgePos, 10, RuinGeometryPalette.HudTime, 210f, ParticleShape.Diamond, 4.5f, 8.5f, 0.32f, 0.54f, upwardDrift: -115f);
                SpawnBurst(dodgePos, 8, Colors.White, 300f, ParticleShape.Shard, 3.5f, 7f, 0.18f, 0.32f);
                break;
            }
            case DefenseResult.Blocked when !cue.GuardBroken:
            {
                TriggerShake(4f);
                Vector2 guardPos = cue.Position + new Vector2(facing * 20f, 0f);
                SpawnRing(guardPos, 10f, 58f, 0.24f, RuinGeometryPalette.PlayerShieldEdge, 3.5f);
                SpawnBurst(guardPos, 8, RuinGeometryPalette.PlayerShieldEdge, 220f, ParticleShape.Shard);
                break;
            }
            case DefenseResult.Hit:
            case DefenseResult.Blocked when cue.GuardBroken:
            {
                TriggerPlayerHitstop(0.05f);
                TriggerShake(10f);
                SpawnRing(cue.Position, 14f, 82f, 0.30f, RuinGeometryPalette.HitCrimson, 4.5f);
                SpawnBurst(cue.Position, 12, RuinGeometryPalette.HitCrimson, 280f, ParticleShape.Shard);
                break;
            }
        }
    }

    private void OnRosterEnemyStrikeActivated(RosterEnemyStrikeCue rosterCue)
    {
        EnemyStrikeCue cue = rosterCue.Cue;
        TriggerShake(8f);
        Color col = RuinGeometryPalette.ForTelegraph(cue.Attack.Kind);
        float endRadius = cue.Attack.Kind == BossAttackKind.DelayedArea ? cue.Attack.HazardRadius : 120f;
        SpawnRing(cue.Origin, 20f, endRadius, 0.28f, col, 4f);
    }

    private void OnRosterEnemyDamaged(RosterEnemyDamagedCue rosterCue)
    {
        EnemyDamagedCue cue = rosterCue.Cue;
        TriggerEnemyHitstop(rosterCue.Enemy, cue.Defeated ? 0.065f : 0.05f);
        TriggerShake(cue.Defeated ? 11f : 6f);
        int facing = _player is not null && GodotObject.IsInstanceValid(_player) && _player.GlobalPosition.X >= cue.Position.X
            ? 1
            : -1;
        SpawnBurst(
            cue.Position + new Vector2(-facing * 18f, -8f),
            cue.Defeated ? 24 : 14,
            RuinGeometryPalette.TelegraphNormal,
            320f,
            ParticleShape.Shard);
        if (cue.Defeated)
        {
            SpawnRing(cue.Position, 16f, 140f, 0.40f, RuinGeometryPalette.TelegraphNormal, 5f);
            if (ReferenceEquals(rosterCue.Enemy, _postureCloseUpEnemy))
                EndPostureCloseUp(clearSlow: true);
        }
    }

    private void OnRosterEnemyShieldDeflected(RosterEnemyShieldDeflectedCue rosterCue)
    {
        ShowMeleeDeflection(rosterCue.Cue.Position, rosterCue.Cue.DefenderFacing);
    }

    private void OnRosterEnemyBladeCounterDeflected(RosterEnemyBladeCounterCue rosterCue)
    {
        ShowMeleeDeflection(rosterCue.Cue.Position, rosterCue.Cue.DefenderFacing);
    }

    private void ShowMeleeDeflection(Vector2 position, int facing)
    {
        Vector2 impactOrigin = position + new Vector2(facing * 32f, -6f);
        TriggerShake(3.5f);
        SpawnRing(impactOrigin, 8f, 54f, 0.20f, RuinGeometryPalette.PlayerShieldEdge, 3f);
        SpawnBurst(impactOrigin, 12, RuinGeometryPalette.PlayerBlade, 290f, ParticleShape.Spark);
        SpawnBurst(impactOrigin, 5, Colors.White, 220f, ParticleShape.Shard);
    }

    private void OnRosterEnemyShieldBroken(RosterEnemyShieldBrokenCue rosterCue)
    {
        EnemyShieldBrokenCue cue = rosterCue.Cue;
        int facing = cue.DefenderFacing >= 0 ? 1 : -1;
        Vector2 shieldOrigin = cue.Position + new Vector2(facing * 32f, -4f);
        TriggerEnemyHitstop(rosterCue.Enemy, 0.06f);
        TriggerShake(9.5f);
        SpawnRing(shieldOrigin, 12f, 118f, 0.36f, RuinGeometryPalette.TelegraphNormal, 5f);
        SpawnRing(shieldOrigin, 8f, 76f, 0.26f, RuinGeometryPalette.PlayerShieldEdge, 3.5f);
        SpawnBurst(shieldOrigin, 18, RuinGeometryPalette.GateStoneLit, 360f, ParticleShape.Shard);
        SpawnBurst(shieldOrigin, 10, RuinGeometryPalette.PlayerBlade, 320f, ParticleShape.Spark);
    }

    private void OnRosterEnemyPostureReduced(RosterEnemyPostureReducedCue rosterCue)
    {
        EnemyPostureReducedCue cue = rosterCue.Cue;
        if (cue.RemainingPosture > 0f)
            SpawnBurst(cue.Position, 5, RuinGeometryPalette.TelegraphNormal, 225f, ParticleShape.Spark);
    }

    private void OnRosterEnemyPostureBreakChanged(RosterEnemyPostureBreakCue rosterCue)
    {
        EnemyPostureBreakCue cue = rosterCue.Cue;
        if (!cue.IsBroken)
        {
            if (ReferenceEquals(rosterCue.Enemy, _postureCloseUpEnemy))
                EndPostureCloseUp(clearSlow: true);
            return;
        }

        TriggerEnemyHitstop(rosterCue.Enemy, 0.08f);
        TriggerShake(11f);
        SpawnFlare(cue.Position, 96f, 64f, 0.18f, 0.38f, RuinGeometryPalette.TelegraphNormal, Colors.White);
        SpawnRing(cue.Position, 10f, 105f, 0.28f, Colors.White, 5.5f);
        SpawnRing(cue.Position, 16f, 165f, 0.48f, RuinGeometryPalette.TelegraphNormal, 5.5f);
        SpawnBurst(cue.Position, 28, RuinGeometryPalette.TelegraphNormal, 390f, ParticleShape.Shard, 5f, 10f, 0.26f, 0.50f);
        SpawnBurst(cue.Position, 14, Colors.White, 480f, ParticleShape.Spark, 4.5f, 9f, 0.20f, 0.38f);

        if (rosterCue.Enemy.IsBoss)
            StartPostureCloseUp(rosterCue.Enemy, cue.Position);
    }

    private void OnRosterEnemyOverloadPulseTriggered(RosterEnemyOverloadPulseCue rosterCue)
    {
        EnemyOverloadPulseCue cue = rosterCue.Cue;
        TriggerShake(12f);
        SpawnRing(cue.Origin, 18f, 260f, 0.45f, RuinGeometryPalette.BossOverloadPulseRing, 6f);
        SpawnRing(cue.Origin, 10f, 175f, 0.34f, RuinGeometryPalette.BossOverloadFissureCore, 4f);
        SpawnBurst(cue.Origin, 22, RuinGeometryPalette.BossOverloadFissureGlow, 380f, ParticleShape.Shard);
    }

    private void OnRosterEnemyUnregistered(EnemyController enemy)
    {
        if (_enemyHitstops.Remove(enemy) && GodotObject.IsInstanceValid(enemy))
            enemy.SetVisualFreeze(false);
        if (ReferenceEquals(enemy, _postureCloseUpEnemy))
            EndPostureCloseUp(clearSlow: true);
    }

    private sealed partial class TimeSlowOverlayControl : Control
    {
        public float Blend { get; set; }
        public float CloseUpBlend { get; set; }
        public float CloseUpFlash { get; set; }
        public Vector2 CloseUpFocusNormalized { get; set; } = new(0.5f, 0.55f);
        internal int RedrawQueuedCount { get; private set; }

        internal void RequestRedraw()
        {
            RedrawQueuedCount++;
            QueueRedraw();
        }

        public override void _Draw()
        {
            if (Blend <= 0.01f && CloseUpBlend <= 0.01f && CloseUpFlash <= 0.01f)
                return;

            Vector2 vp = GetViewportRect().Size;
            if (vp.X <= 1f || vp.Y <= 1f)
                vp = new Vector2(1280f, 720f);

            if (Blend > 0.01f)
            {
                float a = Mathf.Clamp(Blend, 0f, 1f);
                DrawRect(new Rect2(Vector2.Zero, vp), RuinGeometryPalette.TimeSlowField with { A = 0.22f * a });

                float bandWidth = 18f * a;
                Color stripColor = RuinGeometryPalette.TimeSlowEdge with { A = 0.14f * a };
                DrawRect(new Rect2(0f, 0f, vp.X, bandWidth), stripColor);
                DrawRect(new Rect2(0f, vp.Y - bandWidth, vp.X, bandWidth), stripColor);
                DrawRect(new Rect2(10f, 10f, vp.X - 20f, vp.Y - 20f),
                    RuinGeometryPalette.TimeSlowEdge with { A = 0.42f * a }, false, 2f);
            }

            if (CloseUpBlend > 0.01f)
            {
                float c = Mathf.Clamp(CloseUpBlend, 0f, 1f);
                float barHeight = 36f * c;
                Color barColor = RuinGeometryPalette.HudBannerShadow with { A = 0.84f * c };
                Color ruleColor = RuinGeometryPalette.TelegraphNormal with { A = 0.72f * c };

                DrawRect(new Rect2(0f, 0f, vp.X, barHeight), barColor);
                DrawRect(new Rect2(0f, vp.Y - barHeight, vp.X, barHeight), barColor);
                DrawLine(new Vector2(0f, barHeight), new Vector2(vp.X, barHeight), ruleColor, 1.5f);
                DrawLine(new Vector2(0f, vp.Y - barHeight), new Vector2(vp.X, vp.Y - barHeight), ruleColor, 1.5f);

                // Subtle geometric radial focus lines around the perimeter pointing toward the shattered boss
                Vector2 focus = new(vp.X * CloseUpFocusNormalized.X, vp.Y * CloseUpFocusNormalized.Y);
                float outerRadius = vp.Length() * 0.62f;
                float innerRadius = Mathf.Min(vp.X, vp.Y) * 0.46f;
                Color lineColor = RuinGeometryPalette.TelegraphNormal with { A = 0.22f * c };
                const int spokeCount = 12;
                for (int i = 0; i < spokeCount; i++)
                {
                    float angle = i * (Mathf.Tau / spokeCount) + 0.13f;
                    Vector2 dir = new(Mathf.Cos(angle), Mathf.Sin(angle));
                    DrawLine(focus + dir * innerRadius, focus + dir * outerRadius, lineColor, 2.2f, true);
                }
            }

            if (CloseUpFlash > 0.01f)
            {
                DrawRect(new Rect2(Vector2.Zero, vp),
                    RuinGeometryPalette.BossOverloadFissureCore with { A = 0.16f * Mathf.Clamp(CloseUpFlash, 0f, 1f) });
            }
        }
    }
}
