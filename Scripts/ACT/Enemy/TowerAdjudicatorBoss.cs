using System.Collections.Generic;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Enemy;

/// <summary>Real-time sword duel controller for the Tower Adjudicator.</summary>
public partial class TowerAdjudicatorBoss : EnemyController
{
    private static readonly BossAttackDefinition FirstSlash =
        new(BossAttackKind.Normal, "瞬步疾风三连 · 突进金斩", "BLOCK or DODGE",
            15f, 0.56f, 0.20f, 0f, 160f, 0f, StaggersOnPerfectBlock: false);
    private static readonly BossAttackDefinition SecondSlash =
        new(BossAttackKind.Normal, "瞬步疾风三连 · 反手金斩", "BLOCK or DODGE",
            15f, 0.44f, 0.20f, 0f, 160f, 0f, StaggersOnPerfectBlock: false);
    private static readonly BossAttackDefinition CrimsonThrust =
        new(BossAttackKind.BreakGrab, "瞬步疾风三连 · 绯红贯刺", "DODGE or K",
            30f, 0.72f, 0.20f, 0.64f, 205f, 0f);

    private static readonly BossAttackDefinition ChargedCleave =
        new(BossAttackKind.Normal, "蓄力断空重劈", "LATE BLOCK or DODGE",
            24f, 0.88f, 0.20f, 0.55f, 195f, 0f, GuardDamageMultiplier: 1.8f);
    private static readonly BossAttackDefinition BladeVolley =
        new(BossAttackKind.Normal, "跃退飞刃阵", "BLOCK or DODGE",
            15f, 0.50f, 0.42f, 0.45f, 0f, 0f);
    private static readonly BossAttackDefinition BladeCounter =
        new(BossAttackKind.Normal, "架刃当身 · 反斩", "BLOCK or DODGE",
            16f, 0.45f, 0.18f, 0.48f, 170f, 0f);

    private const float ComboStartRange = 270f;
    private const float HeavyStartRange = 175f;
    private const float VolleyRange = 1180f;
    private const float VolleyRetreatSeconds = 0.22f;
    private const float VolleyRetreatSpeed = 540f;
    private const float VolleyHopSpeed = 190f;
    private const float VolleyShotInterval = 0.26f;
    private const ulong FrontalHitWindowMsec = 1600;
    private const int FrontalHitLimit = 3;
    private const float LungeStopDistance = 126f;
    private const float LungeSpeed = 680f;

    private readonly List<EnemyProjectile> _ownedProjectiles = new();
    private int _closeAttackIndex;
    private int _frontalHits;
    private ulong _frontalWindowStartedAt;
    private Vector2 _volleyTarget;
    private int _volleyShotsRemaining;
    private float _nextVolleyShotAt;

    [Export] public float ArenaMinX { get; set; } = float.NegativeInfinity;
    [Export] public float ArenaMaxX { get; set; } = float.PositiveInfinity;

    public override bool HasPosture => true;
    public override bool DefersFrontalSkillContact => CanBladeCounter;
    private bool CanBladeCounter => State is EnemyState.Idle or EnemyState.Chase || IsInLateRecovery;
    public bool IsUsingBladeVolley => (State is EnemyState.Telegraph or EnemyState.Strike) && CurrentAttack == BladeVolley;
    public Vector2 BladeMuzzle => GlobalPosition + new Vector2(Facing * 32f, -10f);
    public Vector2 BladeAimDirection => BladeMuzzle.DirectionTo(_volleyTarget);
    public Vector2 BladeAimPoint => _volleyTarget;

    public TowerAdjudicatorBoss()
    {
        Name = "TowerAdjudicator";
        DisplayName = "高塔裁决者";
        IsBoss = true;
        MaxHp = 50f;
        ChaseSpeed = 150f;
    }

    protected override EnemyVisual CreateVisual() => new TowerAdjudicatorVisual { Name = "Visual" };

    protected override bool ShouldEnterHitstunOnDamage() => false;
    protected override bool AllowContinuousStrikeResolution => IsLungingAttack;

    private bool IsLungingAttack => CurrentAttack == FirstSlash || CurrentAttack == CrimsonThrust;

    protected override void ThinkIdleOrChase()
    {
        if (TargetPlayer is not { } player || !IsInstanceValid(player))
        {
            base.ThinkIdleOrChase();
            return;
        }

        if (CanStartAttack && IsInAttackRange(ComboStartRange))
        {
            Velocity = Velocity with { X = 0f };
            switch (_closeAttackIndex)
            {
                case 1 when IsInAttackRange(HeavyStartRange):
                    TryBeginTelegraph(ChargedCleave);
                    _closeAttackIndex = 2;
                    break;
                case 2:
                    BeginBladeVolley(player.GlobalPosition);
                    _closeAttackIndex = 0;
                    break;
                default:
                    TryBeginTelegraph(FirstSlash);
                    _closeAttackIndex = 1;
                    break;
            }
            return;
        }

        if (CanStartAttack && GlobalPosition.DistanceTo(player.GlobalPosition) <= VolleyRange)
        {
            BeginBladeVolley(player.GlobalPosition);
            return;
        }

        base.ThinkIdleOrChase();
    }

    protected override BossAttackDefinition SelectNextAttack() => FirstSlash;

    private void BeginBladeVolley(Vector2 target)
    {
        _volleyTarget = target;
        Velocity = Velocity with { X = 0f };
        if (IsOnFloor() && GetRetreatSpeed(1f / Engine.PhysicsTicksPerSecond) != 0f)
            Velocity = Velocity with { Y = -VolleyHopSpeed };
        TryBeginTelegraph(BladeVolley);
    }

    protected override float GetTelegraphHorizontalVelocity(float dt)
        => IsUsingBladeVolley && TelegraphProgress * BladeVolley.TelegraphSeconds < VolleyRetreatSeconds
            ? GetRetreatSpeed(dt) : 0f;

    private float GetRetreatSpeed(float dt)
    {
        float distanceToBoundary = Facing > 0 ? GlobalPosition.X - ArenaMinX : ArenaMaxX - GlobalPosition.X;
        float speed = Mathf.Min(VolleyRetreatSpeed, Mathf.Max(0f, distanceToBoundary) / Mathf.Max(dt, 0.001f));
        return -Facing * speed;
    }

    protected override void BeginStrike()
    {
        if (CurrentAttack == BladeVolley)
        {
            _volleyShotsRemaining = 2;
            _nextVolleyShotAt = Now;
        }
        base.BeginStrike();
    }

    protected override void ResolveStrike()
    {
        if (CurrentAttack != BladeVolley)
        {
            base.ResolveStrike();
            return;
        }

        if (_volleyShotsRemaining == 0 || Now < _nextVolleyShotAt)
            return;

        _volleyShotsRemaining--;
        _nextVolleyShotAt = Now + VolleyShotInterval;
        SpawnBlade();
    }

    private void SpawnBlade()
    {
        _ownedProjectiles.RemoveAll(projectile => !IsInstanceValid(projectile) || projectile.IsConsumed);
        Vector2 origin = BladeMuzzle;
        Vector2 direction = BladeAimDirection;
        if (direction == Vector2.Zero)
            direction = new Vector2(Facing, 0f);
        var blade = new EnemyProjectile();
        GetParent().AddChild(blade);
        blade.Initialize(origin, direction, EnemyProjectile.DefaultEnemySpeed, BladeVolley.Damage, this);
        _ownedProjectiles.Add(blade);
        EmitProjectileFired(new EnemyProjectileFiredCue(origin, direction, blade.Damage));
    }

    protected override bool ProcessCustomPhysicsState(float dt)
    {
        if (State == EnemyState.Strike && IsLungingAttack && TargetPlayer is { } player && IsInstanceValid(player))
        {
            float ahead = (player.GlobalPosition.X - GlobalPosition.X) * Facing;
            float spaceToLunge = Facing > 0 ? ArenaMaxX - GlobalPosition.X : GlobalPosition.X - ArenaMinX;
            float remaining = Mathf.Max(0f, Mathf.Min(ahead - LungeStopDistance, spaceToLunge));
            Velocity = Velocity with { X = Facing * Mathf.Min(LungeSpeed, remaining / Mathf.Max(dt, 0.001f)) };
        }
        return false;
    }

    protected override bool IsTargetInStrikeThreat()
        => TargetPlayer is { } player && (player.GlobalPosition.X - GlobalPosition.X) * Facing >= 0f &&
           base.IsTargetInStrikeThreat();

    protected override void OnStrikeEnded()
    {
        Velocity = Velocity with { X = 0f };
        if (CurrentAttack == FirstSlash)
            TryBeginTelegraph(SecondSlash);
        else if (CurrentAttack == SecondSlash)
            TryBeginTelegraph(CrimsonThrust);
        else
            base.OnStrikeEnded();
    }

    protected override void OnStrikeResolved(AttackResolution resolution)
    {
        if (resolution.Result != DefenseResult.PerfectBlocked)
            return;

        if (CurrentAttack == ChargedCleave)
        {
            ApplyPerfectBlockPosture(45f);
            EnterHitstun("charged cleave parried", 0.90f);
        }
        else if (!CurrentAttack.StaggersOnPerfectBlock)
            ApplyPerfectBlockPosture();
        else
            base.OnStrikeResolved(resolution);
    }

    protected override void OnRecoverEnded()
    {
        SetNextAttackCooldown(0.14f);
        base.OnRecoverEnded();
    }

    protected override bool ShouldDeflectHit(in EnemyHitContext hit)
    {
        if (hit.IsReflectedProjectile || hit.Damage <= 0f)
            return false;

        if (!hit.IsFrontalStrike(GlobalPosition, Facing))
        {
            _frontalHits = 0;
            return false;
        }

        if (!CanBladeCounter)
            return false;

        ulong now = NowMsec;
        if (_frontalHits == 0 || now - _frontalWindowStartedAt > FrontalHitWindowMsec)
        {
            _frontalWindowStartedAt = now;
            _frontalHits = 0;
        }
        return ++_frontalHits == FrontalHitLimit;
    }

    protected override void OnHitDeflected(in EnemyHitContext hit)
    {
        _frontalHits = 0;
        Velocity = Velocity with { X = 0f };
        TryBeginTelegraph(BladeCounter);
        EmitBladeCounterDeflected(new EnemyBladeCounterCue(GlobalPosition, Facing));
    }

    protected override void OnReset()
    {
        _closeAttackIndex = 0;
        _frontalHits = 0;
        ClearOwnedBlades();
    }

    protected override void OnDamagedPostApply(bool defeated)
    {
        if (defeated)
            ClearOwnedBlades();
    }

    public override void _ExitTree()
    {
        ClearOwnedBlades();
        base._ExitTree();
    }

    private void ClearOwnedBlades()
    {
        foreach (EnemyProjectile blade in _ownedProjectiles)
        {
            if (IsInstanceValid(blade) && !blade.IsConsumed)
                blade.Consume();
        }
        _ownedProjectiles.Clear();
    }
}
