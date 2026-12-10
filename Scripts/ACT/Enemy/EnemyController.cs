using System;
using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;

namespace ACTSpike.ACT.Enemy;

public enum EnemyState { Spawn, Idle, Chase, Telegraph, Strike, Recover, Hitstun, ShieldBroken, Dead, Victory, PostureBroken }

public enum BossAttackKind
{
    Normal,
    BreakGrab,
    DelayedArea
}

/// <summary>Resolved attack data used by timestamp-driven enemy state machines.</summary>
public readonly record struct BossAttackDefinition(
    BossAttackKind Kind,
    string Name,
    string ResponseHint,
    float Damage,
    float TelegraphSeconds,
    float ActiveSeconds,
    float RecoverySeconds,
    float Range,
    float HazardRadius,
    float GuardDamageMultiplier = 1f,
    bool StaggersOnPerfectBlock = true)
{
    public static BossAttackDefinition CreateNormal(CombatWindowConfig windows)
        => new(
            BossAttackKind.Normal,
            "NORMAL STRIKE",
            "BLOCK or DODGE",
            windows.NormalAttackDamage,
            windows.NormalAttackTelegraphSeconds,
            windows.NormalAttackActiveSeconds,
            windows.NormalAttackRecoverySeconds,
            windows.NormalAttackRange,
            0f);

    public static BossAttackDefinition CreateBreakGrab(CombatWindowConfig windows)
        => new(
            BossAttackKind.BreakGrab,
            "BREAK GRAB",
            "DODGE or K",
            windows.BreakGrabDamage,
            windows.BreakGrabTelegraphSeconds,
            windows.BreakGrabActiveSeconds,
            windows.BreakGrabRecoverySeconds,
            windows.BreakGrabRange,
            0f);

    public static BossAttackDefinition CreateDelayedArea(CombatWindowConfig windows)
        => new(
            BossAttackKind.DelayedArea,
            "DELAYED AREA",
            "MOVE or TIME SLOW",
            windows.DelayedAreaDamage,
            windows.DelayedAreaTelegraphSeconds,
            windows.DelayedAreaActiveSeconds,
            windows.DelayedAreaRecoverySeconds,
            0f,
            windows.DelayedAreaRadius);
}

/// <summary>
/// Generic enemy survival, directional hit-intake, real-timestamp state machine,
/// hurtbox/body setup, overhead health bar hook, and read-only presentation event base.
/// Boss-specific attack cycles and enemy archetype AI live in dedicated subclasses.
/// </summary>
public partial class EnemyController : CharacterBody2D
{
    protected virtual BossPostureConfig? PostureTuning => null;
    private ulong PostureRechargeDelayMsec => (ulong)((PostureTuning?.RechargeDelaySeconds ?? 4f) * 1000f);
    private float PostureRechargePerMsec => (PostureTuning?.RechargePerSecond ?? 12f) / 1000f;
    private ulong PostureBreakDurationMsec => (ulong)((PostureTuning?.BreakDurationSeconds ?? 2.2f) * 1000f);

    [Export] public float MaxHp { get; set; } = 6f;
    [Export] public float ChaseSpeed { get; set; } = 90f;
    [Export] public float Gravity { get; set; } = 1200f;
    [Export] public bool IsBoss { get; set; }
    [Export] public string DisplayName { get; set; } = "遗迹敌兵";
    public float Hp { get; private set; }
    public int Facing { get; protected set; } = -1;
    public EnemyVisual Visual { get; private set; } = null!;

    public CombatWindowConfig Windows { get; set; } = new();
    public EnemyState State { get; private set; } = EnemyState.Spawn;
    public EnemyState PreviousChaseState { get; private set; } = EnemyState.Idle;
    public BossAttackDefinition CurrentAttack => _hasCurrentAttack ? _currentAttack : CreateNormalAttackDefinition();
    public BossAttackKind CurrentAttackKind => CurrentAttack.Kind;
    public bool IsDefeated => State is EnemyState.Dead or EnemyState.Victory;
    public bool IsShieldBroken => State == EnemyState.ShieldBroken;
    public virtual bool HasPosture => false;
    public float MaxPosture => HasPosture ? PostureTuning?.MaxPosture ?? 100f : 0f;
    public float Posture { get; private set; }
    public float PostureRatio => HasPosture ? Posture / MaxPosture : 0f;
    private bool _posturePunishUsed;

    internal bool TryClaimPosturePunish()
    {
        if (_posturePunishUsed)
            return false;
        _posturePunishUsed = true;
        return true;
    }

    public bool IsPostureBroken => State == EnemyState.PostureBroken;
    public float IncomingDamageMultiplier => IsPostureBroken ? 2f : 1f;
    public bool ShowsOverheadHealthBar => !IsBoss && !IsDefeated;
    public virtual AttackTokenPool AttackTokenPoolKind => AttackTokenPool.Melee;
    public virtual bool UsesEncounterAttackToken => !IsBoss;
    public bool HoldsAttackToken => _attackCoordinator is not null && _attackCoordinator.HoldsToken(this);
    /// <summary>Normalized 0..1 telegraph progress computed from real timestamps.</summary>
    public float TelegraphProgress => State == EnemyState.Telegraph
        ? Mathf.Clamp((Now - _telegraphStartedAt) / Mathf.Max(0.001f, CurrentAttack.TelegraphSeconds), 0f, 1f)
        : 0f;

    /// <summary>Read-only presentation cues for visual/audio layers (never mutate combat state).</summary>
    public event Action<EnemyTelegraphCue>? TelegraphStarted;
    public event Action<EnemyStrikeCue>? StrikeActivated;
    public event Action<EnemyDamagedCue>? Damaged;
    public event Action<EnemyShieldDeflectedCue>? ShieldDeflected;
    public event Action<EnemyBladeCounterCue>? BladeCounterDeflected;
    public event Action<EnemyShieldBrokenCue>? ShieldBroken;
    public event Action<EnemyProjectileFiredCue>? ProjectileFired;
    public event Action<EnemyOverloadPulseCue>? OverloadPulseTriggered;
    public event Action<EnemyPostureReducedCue>? PostureReduced;
    public event Action<EnemyPostureBreakCue>? PostureBreakChanged;

    public virtual bool IsInvulnerable => false;
    public virtual bool HasFrontalDefense => false;
    public bool IsFrontalDefenseActive => HasFrontalDefense && !IsShieldBroken && !IsPostureBroken && !IsDefeated;
    public virtual bool DefersFrontalSkillContact => IsFrontalDefenseActive;
    public virtual bool IsFacingLocked =>
        State is EnemyState.Telegraph or EnemyState.Strike or EnemyState.Recover
            or EnemyState.Hitstun or EnemyState.ShieldBroken or EnemyState.PostureBroken
            or EnemyState.Dead or EnemyState.Victory;

    private PlayerController? _player;
    private TimeSlowManager? _timeSlow;
    private EncounterAttackCoordinator? _attackCoordinator;
    private BossAttackDefinition _currentAttack;
    private bool _hasCurrentAttack;
    private BossAttackDefinition _pendingAttack;
    private bool _hasPendingAttack;
    private float _stateEndsAt;
    private float _telegraphStartedAt;
    private float _nextAttackAllowedAt;
    private bool _strikeResolved;
    private ulong _postureRechargeFrom;
    private ulong _postureBreakEndsAt;

    protected PlayerController? TargetPlayer => _player;
    protected TimeSlowManager? BoundTimeSlow => _timeSlow;
    protected virtual ulong NowMsec => CombatClock.WorldNowMsec;
    protected float Now => NowMsec / 1000f;
    protected virtual ulong PostureNowMsec => NowMsec;
    protected bool CanStartAttack => Now >= _nextAttackAllowedAt;
    protected bool IsInLateRecovery => State == EnemyState.Recover &&
        Now >= _stateEndsAt - CurrentAttack.RecoverySeconds * 0.5f;
    protected virtual Vector2 BodySize => new(52f, 100f);
    protected virtual bool AllowContinuousStrikeResolution => false;

    public override void _Ready()
    {
        CollisionLayer = CombatCollisionMasks.ActorBody;
        CollisionMask = CombatCollisionMasks.WorldGeometry;
        AddChild(new CollisionShape2D
        {
            Shape = new RectangleShape2D { Size = BodySize },
            Name = "BodyShape"
        });

        var hurtbox = new Area2D
        {
            Name = "Hurtbox",
            CollisionLayer = CombatCollisionMasks.EnemyHurtbox,
            CollisionMask = CombatCollisionMasks.None,
            Monitoring = false,
            Monitorable = true
        };
        hurtbox.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = BodySize } });
        hurtbox.AddToGroup("enemy_hurtbox");
        AddChild(hurtbox);

        Visual = CreateVisual();
        AddChild(Visual);
        Visual.Bind(this, _player);
        Visual.BindTimeSlow(_timeSlow);
    }

    protected virtual EnemyVisual CreateVisual() => new EnemyVisual { Name = "Visual" };

    public void Bind(PlayerController player, CombatWindowConfig windows)
    {
        ReleaseAttackToken();
        _player = player;
        Windows = windows;
        Hp = MaxHp;
        _hasCurrentAttack = false;
        _hasPendingAttack = false;
        _strikeResolved = false;
        _nextAttackAllowedAt = Now + Windows.EnemyInitialDelaySeconds;
        _stateEndsAt = Now + Windows.BossSpawnSeconds;
        ResetPosture();
        OnReset();
        SetState(EnemyState.Spawn, "spawn");
        UpdateFacing();
        Visual?.Bind(this, player);
    }

    public void BindTimeSlow(TimeSlowManager? timeSlow)
    {
        _timeSlow = timeSlow;
        Visual?.BindTimeSlow(timeSlow);
    }

    public void BindAttackCoordinator(EncounterAttackCoordinator? coordinator)
    {
        if (ReferenceEquals(_attackCoordinator, coordinator))
            return;
        ReleaseAttackToken();
        _attackCoordinator = coordinator;
    }

    public override void _ExitTree()
    {
        ReleaseAttackToken();
    }

    /// <summary>Delegates local visual-only freeze to the enemy's visual node without touching Engine.TimeScale.</summary>
    public void SetVisualFreeze(bool frozen) => Visual?.SetVisualFreeze(frozen);

    public override void _PhysicsProcess(double delta)
    {
        var dt = (float)delta;
        if (!IsOnFloor()) Velocity = Velocity with { Y = Velocity.Y + Gravity * dt };
        UpdateFacing();

        if (HasPosture)
            UpdatePosture();

        if (IsPostureBroken)
        {
            Velocity = Velocity with { X = 0f };
            if (IsInsideTree()) MoveAndSlide();
            return;
        }

        if (ProcessCustomPhysicsState(dt))
        {
            if (IsInsideTree()) MoveAndSlide();
            return;
        }

        switch (State)
        {
            case EnemyState.Spawn:
                Velocity = Velocity with { X = 0 };
                if (Now >= _stateEndsAt) SetState(EnemyState.Idle, "spawn complete");
                break;
            case EnemyState.Dead:
                Velocity = Vector2.Zero;
                if (Now >= _stateEndsAt) SetState(EnemyState.Victory, "victory confirmed");
                break;
            case EnemyState.Victory:
                Velocity = Vector2.Zero;
                break;
            case EnemyState.Hitstun:
            case EnemyState.ShieldBroken:
                Velocity = Velocity with { X = 0 };
                if (Now >= _stateEndsAt)
                {
                    SetState(
                        PreviousChaseState,
                        State == EnemyState.ShieldBroken ? "recovered from shield break" : "recovered from hitstun");
                }
                break;
            case EnemyState.Telegraph:
                Velocity = Velocity with { X = GetTelegraphHorizontalVelocity(dt) };
                if (Now >= _stateEndsAt) BeginStrike();
                break;
            case EnemyState.Strike:
                if (!_strikeResolved) ResolveStrike();
                if (State == EnemyState.Strike && Now >= _stateEndsAt)
                    OnStrikeEnded();
                break;
            case EnemyState.Recover:
                Velocity = Velocity with { X = 0 };
                if (Now >= _stateEndsAt) OnRecoverEnded();
                break;
            default:
                ThinkIdleOrChase();
                break;
        }
        if (IsInsideTree()) MoveAndSlide();
    }

    protected virtual bool ProcessCustomPhysicsState(float dt) => false;

    protected virtual float GetTelegraphHorizontalVelocity(float dt) => 0f;

    protected virtual void OnStrikeEnded()
    {
        if (!_strikeResolved && AllowContinuousStrikeResolution)
        {
            _strikeResolved = true;
            GD.Print($"[Enemy] {CurrentAttack.Name} whiffed (outside threat)");
            SetNextAttackCooldown(Windows.EnemyAttackCooldown);
        }
        _stateEndsAt = Now + CurrentAttack.RecoverySeconds;
        SetState(EnemyState.Recover, $"{CurrentAttack.Name} active window ended");
    }

    protected virtual void OnRecoverEnded()
    {
        SetState(EnemyState.Idle, "recovered");
    }

    protected void ClearPendingAttack() => _hasPendingAttack = false;

    protected virtual void UpdateFacing()
    {
        if (IsFacingLocked || _player is null || !GodotObject.IsInstanceValid(_player))
            return;
        Facing = _player.GlobalPosition.X >= GlobalPosition.X ? 1 : -1;
    }

    protected void SetFacing(int facing) => Facing = facing >= 0 ? 1 : -1;

    protected void SetNextAttackCooldown(float delaySeconds) => _nextAttackAllowedAt = Now + delaySeconds;

    protected virtual void ThinkIdleOrChase()
    {
        if (_player is null || !GodotObject.IsInstanceValid(_player))
        {
            Velocity = Velocity with { X = 0 };
            SetState(EnemyState.Idle, "no target");
            return;
        }

        float distance = _player.GlobalPosition.DistanceTo(GlobalPosition);
        bool inRange = distance <= Windows.EnemyAttackRange &&
                       Mathf.Abs(_player.GlobalPosition.Y - GlobalPosition.Y) < 90f;

        if (inRange && CanStartAttack && TryBeginTelegraph())
            return;

        if (distance > Windows.EnemyAttackRange * 0.7f)
        {
            PreviousChaseState = EnemyState.Chase;
            SetState(EnemyState.Chase, "chasing player");
            float dir = Mathf.Sign(_player.GlobalPosition.X - GlobalPosition.X);
            Velocity = Velocity with { X = dir * ChaseSpeed };
        }
        else
        {
            PreviousChaseState = EnemyState.Idle;
            SetState(EnemyState.Idle, "holding position");
            Velocity = Velocity with { X = 0 };
        }
    }

    protected virtual BossAttackDefinition SelectNextAttack() => CreateNormalAttackDefinition();

    protected virtual float EstimateExpectedHitLeadSeconds(BossAttackDefinition attack)
        => Mathf.Max(0f, attack.TelegraphSeconds);

    protected bool TryAcquireAttackToken(BossAttackDefinition attack, float nowRealSec)
    {
        if (!UsesEncounterAttackToken || _attackCoordinator is null)
            return true;

        float expectedHitRealSec = nowRealSec + EstimateExpectedHitLeadSeconds(attack);
        return _attackCoordinator.TryAcquire(this, AttackTokenPoolKind, expectedHitRealSec);
    }

    protected void ReleaseAttackToken()
    {
        _attackCoordinator?.Release(this);
    }

    protected bool TryBeginTelegraph()
    {
        if (!_hasPendingAttack)
        {
            _pendingAttack = SelectNextAttack();
            _hasPendingAttack = true;
        }

        if (!TryBeginTelegraph(_pendingAttack))
            return false;

        _hasPendingAttack = false;
        return true;
    }

    protected bool TryBeginTelegraph(BossAttackDefinition attack)
    {
        float now = Now;
        if (!TryAcquireAttackToken(attack, now))
            return false;

        _currentAttack = attack;
        _hasCurrentAttack = true;
        _strikeResolved = false;
        _telegraphStartedAt = now;
        _stateEndsAt = now + attack.TelegraphSeconds;
        SetState(EnemyState.Telegraph, $"{attack.Name} telegraph: {attack.ResponseHint}");
        TelegraphStarted?.Invoke(new EnemyTelegraphCue(attack, GlobalPosition, now));
        GD.Print($"[Enemy] telegraph {attack.Name} | response {attack.ResponseHint} | " +
                 $"telegraph {attack.TelegraphSeconds:0.00}s active {attack.ActiveSeconds:0.00}s " +
                 $"recovery {attack.RecoverySeconds:0.00}s damage {attack.Damage:0}");
        return true;
    }

    protected virtual void BeginStrike()
    {
        _stateEndsAt = Now + CurrentAttack.ActiveSeconds;
        SetState(EnemyState.Strike, $"{CurrentAttack.Name} active");
        StrikeActivated?.Invoke(new EnemyStrikeCue(CurrentAttack, GlobalPosition));
    }

    public Rect2 GetBreakGrabRect(bool includeLunge = false)
    {
        float rear = -BreakGrabRearReach * Facing;
        float front = (CurrentAttack.Range + (includeLunge ? GetBreakGrabLungeDistance() : 0f)) * Facing;
        return new Rect2(Mathf.Min(rear, front), -60f, Mathf.Abs(front - rear), 110f);
    }

    protected virtual float BreakGrabRearReach => CurrentAttack.Range;

    protected virtual float GetBreakGrabLungeDistance() => 0f;

    protected virtual bool IsTargetInStrikeThreat()
    {
        if (CurrentAttackKind == BossAttackKind.DelayedArea)
            return _player is not null && GodotObject.IsInstanceValid(_player) &&
                   _player.GlobalPosition.DistanceTo(GlobalPosition) <= CurrentAttack.HazardRadius;

        if (CurrentAttackKind != BossAttackKind.BreakGrab)
            return IsInAttackRange(CurrentAttack.Range);

        Rect2 bounds = GetBreakGrabRect();
        Vector2 offset = _player!.GlobalPosition - GlobalPosition;
        return offset.X >= bounds.Position.X && offset.X <= bounds.End.X &&
               offset.Y >= bounds.Position.Y && offset.Y <= bounds.End.Y;
    }

    protected virtual void ResolveStrike()
    {
        if (_player is null || !GodotObject.IsInstanceValid(_player))
        {
            _strikeResolved = true;
            SetNextAttackCooldown(Windows.EnemyAttackCooldown);
            return;
        }

        if (!IsTargetInStrikeThreat())
        {
            if (!AllowContinuousStrikeResolution)
            {
                _strikeResolved = true;
                GD.Print($"[Enemy] {CurrentAttack.Name} whiffed (outside threat)");
                SetNextAttackCooldown(Windows.EnemyAttackCooldown);
            }
            return;
        }

        _strikeResolved = true;
        bool answered = _player.TryReceiveEnemyAttack(CurrentAttack, out AttackResolution resolution);
        GD.Print(answered
            ? $"[Enemy] {CurrentAttack.Name} answered: {resolution.Result}"
            : $"[Enemy] {CurrentAttack.Name} landed: {resolution.Result} (player hp {_player.Hp:0})");
        OnStrikeResolved(resolution);

        SetNextAttackCooldown(Windows.EnemyAttackCooldown);
    }

    protected bool IsInAttackRange(float range)
        => _player is not null &&
           _player.GlobalPosition.DistanceTo(GlobalPosition) <= range &&
           Mathf.Abs(_player.GlobalPosition.Y - GlobalPosition.Y) < 110f;

    protected virtual bool ShouldDeflectHit(in EnemyHitContext hit)
        => IsFrontalDefenseActive && hit.IsFrontalStrike(GlobalPosition, Facing);

    protected virtual void OnHitDeflected(in EnemyHitContext hit)
    {
        GD.Print($"[Enemy] frontal shield deflected {(hit.IsDirectionalSkill ? "skill" : "attack")} ({hit.Damage:0})");
        ShieldDeflected?.Invoke(new EnemyShieldDeflectedCue(hit, GlobalPosition, Facing));
    }

    protected virtual bool ShouldEnterHitstunOnDamage() => true;

    protected virtual void OnDamagedPostApply(bool defeated) { }

    protected virtual void OnStrikeResolved(AttackResolution resolution)
    {
        if (resolution.EnemyStaggered)
        {
            ApplyPerfectBlockPosture();
            if (IsPostureBroken) return;
            EnterHitstun("staggered by perfect block");
        }
    }

    /// <summary>
    /// Resolves an incoming directional strike against this enemy, supporting frontal shield
    /// deflection and directional skill centerline back-piercing.
    /// </summary>
    public EnemyHitOutcome TakeHit(in EnemyHitContext hit) => TakeHit(hit, out _);

    public EnemyHitOutcome TakeHit(in EnemyHitContext hit, out float resolvedDamage)
    {
        EndExpiredPostureBreak();
        resolvedDamage = 0f;
        if (State == EnemyState.Spawn)
        {
            GD.Print("[Enemy] damage ignored during spawn");
            return EnemyHitOutcome.Ignored;
        }
        if (State is EnemyState.Dead or EnemyState.Victory)
            return EnemyHitOutcome.Ignored;
        if (IsInvulnerable)
        {
            GD.Print("[Enemy] damage ignored (invulnerable)");
            return EnemyHitOutcome.Ignored;
        }

        if (ShouldDeflectHit(hit))
        {
            OnHitDeflected(hit);
            return EnemyHitOutcome.Deflected;
        }

        resolvedDamage = hit.IsReflectedProjectile ? hit.Damage : hit.Damage * IncomingDamageMultiplier;
        Hp -= resolvedDamage;
        if (Hp <= 0)
        {
            Hp = 0;
            ReleaseAttackToken();
            _stateEndsAt = Now + Windows.VictoryDelaySeconds;
            SetState(EnemyState.Dead, "destroyed");
            Damaged?.Invoke(new EnemyDamagedCue(resolvedDamage, Hp, MaxHp, Defeated: true, GlobalPosition));
            OnDamagedPostApply(defeated: true);
            return EnemyHitOutcome.Damaged;
        }

        if (HasPosture && resolvedDamage > 0f && !IsPostureBroken)
        {
            _postureRechargeFrom = PostureNowMsec + PostureRechargeDelayMsec;
            if (hit.IsReflectedProjectile)
                ReducePosture(PostureTuning?.ReflectedProjectileLoss ?? 28f, EnemyPostureSource.ReflectedProjectile);
            else if (hit.IsDirectionalSkill)
                ReducePosture(PostureTuning?.DirectionalSkillLoss ?? 16f, EnemyPostureSource.DirectionalSkill);
            else if (hit.IsFrontalStrike(GlobalPosition, Facing))
                ReducePosture((PostureTuning?.FrontalSlashLoss ?? 6f) + hit.SlashPostureBonus, EnemyPostureSource.FrontalSlash);
        }

        if (!IsShieldBroken && !IsPostureBroken && ShouldEnterHitstunOnDamage())
            EnterHitstun($"took {resolvedDamage:0} damage");
        Damaged?.Invoke(new EnemyDamagedCue(resolvedDamage, Hp, MaxHp, Defeated: false, GlobalPosition));
        OnDamagedPostApply(defeated: false);
        return EnemyHitOutcome.Damaged;
    }

    /// <summary>Convenience wrapper for direct non-directional damage (bypasses frontal shields).</summary>
    public bool TakeDamage(float damage)
    {
        var directHit = new EnemyHitContext(
            Damage: damage,
            AttackerOrigin: GlobalPosition - new Vector2(Facing, 0f),
            MotionDirection: new Vector2(Facing, 0f),
            IsDirectionalSkill: false,
            CrossedTargetCenterline: false);
        return TakeHit(directHit) == EnemyHitOutcome.Damaged;
    }

    /// <summary>Enters「破盾失衡」(shield-broken stagger), dropping frontal defense and releasing any held attack token.</summary>
    public void EnterShieldBreak(float durationSeconds, string reason = "shield broken")
    {
        if (IsDefeated || IsPostureBroken) return;
        float clampedDuration = Mathf.Max(0f, durationSeconds);
        bool wasShieldBroken = State == EnemyState.ShieldBroken;
        ReleaseAttackToken();
        _stateEndsAt = Now + clampedDuration;
        SetState(EnemyState.ShieldBroken, reason);
        if (!wasShieldBroken && State == EnemyState.ShieldBroken)
            ShieldBroken?.Invoke(new EnemyShieldBrokenCue(GlobalPosition, Facing, clampedDuration));
    }

    protected void EnterHitstun(string reason) => EnterHitstun(reason, Windows.HitstunSeconds);

    protected void EnterHitstun(string reason, float durationSeconds)
    {
        if (IsPostureBroken) return;
        ReleaseAttackToken();
        _stateEndsAt = Now + Mathf.Max(0f, durationSeconds);
        SetState(EnemyState.Hitstun, reason);
    }

    protected void EmitProjectileFired(EnemyProjectileFiredCue cue) => ProjectileFired?.Invoke(cue);

    protected void EmitBladeCounterDeflected(EnemyBladeCounterCue cue) => BladeCounterDeflected?.Invoke(cue);

    protected void EmitOverloadPulseTriggered(EnemyOverloadPulseCue cue) => OverloadPulseTriggered?.Invoke(cue);

    protected virtual void OnReset() { }

    protected void ApplyPerfectBlockPosture(float? amount = null)
        => ReducePosture(amount ?? PostureTuning?.PerfectBlockLoss ?? 30f, EnemyPostureSource.PerfectBlock);

    protected void ReforgePosture()
    {
        ResetPosture();
        if (IsPostureBroken)
            SetState(EnemyState.Idle, "posture reforged");
    }

    private void ResetPosture()
    {
        Posture = MaxPosture;
        _postureRechargeFrom = 0;
        _postureBreakEndsAt = 0;
    }

    private void ReducePosture(float amount, EnemyPostureSource source)
    {
        if (!HasPosture || IsDefeated || IsPostureBroken || State == EnemyState.Spawn || amount <= 0f)
            return;

        ulong now = PostureNowMsec;
        float loss = Mathf.Min(Posture, amount);
        Posture -= loss;
        _postureRechargeFrom = now + PostureRechargeDelayMsec;
        bool depleted = Posture == 0f;
        if (depleted)
        {
            ClearPendingAttack();
            _hasCurrentAttack = false;
            _strikeResolved = true;
            Velocity = Velocity with { X = 0f };
            _posturePunishUsed = false;
            _postureBreakEndsAt = now + PostureBreakDurationMsec;
            SetState(EnemyState.PostureBroken, "posture broken");
            OnPostureBroken();
        }
        PostureReduced?.Invoke(new EnemyPostureReducedCue(source, loss, Posture, GlobalPosition));
        if (depleted && IsPostureBroken)
            PostureBreakChanged?.Invoke(new EnemyPostureBreakCue(true, GlobalPosition, PostureBreakDurationMsec / 1000f));
    }

    protected virtual void OnPostureBroken() { }

    private void UpdatePosture()
    {
        EndExpiredPostureBreak();
        if (IsPostureBroken || State == EnemyState.Spawn || IsDefeated || Posture >= MaxPosture)
            return;

        ulong now = PostureNowMsec;
        if (now <= _postureRechargeFrom)
            return;

        Posture = Mathf.Min(MaxPosture, Posture + (now - _postureRechargeFrom) * PostureRechargePerMsec);
        _postureRechargeFrom = now;
    }

    private void EndExpiredPostureBreak()
    {
        if (IsPostureBroken && PostureNowMsec >= _postureBreakEndsAt)
            ReforgePosture();
    }

    public void ResetTo(Vector2 position)
    {
        ReleaseAttackToken();
        Position = position;
        Velocity = Vector2.Zero;
        Hp = MaxHp;
        _hasCurrentAttack = false;
        _hasPendingAttack = false;
        _nextAttackAllowedAt = Now + Windows.EnemyInitialDelaySeconds;
        _stateEndsAt = Now + Windows.BossSpawnSeconds;
        _strikeResolved = false;
        ResetPosture();
        OnReset();
        SetState(EnemyState.Spawn, "round reset");
        UpdateFacing();
    }

    protected BossAttackDefinition CreateNormalAttackDefinition()
        => BossAttackDefinition.CreateNormal(Windows);

    protected void SetState(EnemyState next, string reason)
    {
        if (State == next) return;
        bool endingPostureBreak = IsPostureBroken;
        GD.Print($"[Enemy] {State} -> {next} ({reason})");
        State = next;
        if (next is not (EnemyState.Telegraph or EnemyState.Strike))
            ReleaseAttackToken();
        if (endingPostureBreak)
            PostureBreakChanged?.Invoke(new EnemyPostureBreakCue(false, GlobalPosition, 0f));
    }
}
