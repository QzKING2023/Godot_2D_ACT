using System;
using System.Collections.Generic;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Enemy;

/// <summary>Real-time sword duel controller for the Tower Adjudicator.</summary>
public partial class TowerAdjudicatorBoss : EnemyController
{
    private static readonly BossAttackDefinition DefaultFirstSlash =
        new(BossAttackKind.Normal, "瞬步疾风三连 · 突进金斩", "BLOCK or DODGE",
            15f, 0.56f, 0.20f, 0f, 160f, 0f, StaggersOnPerfectBlock: false);
    private static readonly BossAttackDefinition DefaultSecondSlash =
        new(BossAttackKind.Normal, "瞬步疾风三连 · 反手金斩", "BLOCK or DODGE",
            15f, 0.44f, 0.20f, 0f, 160f, 0f, StaggersOnPerfectBlock: false);
    private static readonly BossAttackDefinition DefaultCrimsonThrust =
        new(BossAttackKind.BreakGrab, "瞬步疾风三连 · 绯红贯刺", "DODGE or K",
            30f, 0.72f, 0.20f, 0.64f, 205f, 0f);

    private static readonly BossAttackDefinition DefaultChargedCleave =
        new(BossAttackKind.Normal, "蓄力断空重劈", "LATE BLOCK or DODGE",
            24f, 0.88f, 0.20f, 0.55f, 195f, 0f, GuardDamageMultiplier: 1.8f);
    private static readonly BossAttackDefinition DefaultBladeVolley =
        new(BossAttackKind.Normal, "跃退飞刃阵", "BLOCK or DODGE",
            15f, 0.50f, 0.42f, 0.45f, 0f, 0f);
    private static readonly BossAttackDefinition DefaultBladeCounter =
        new(BossAttackKind.Normal, "架刃当身 · 反斩", "BLOCK or DODGE",
            16f, 0.45f, 0.18f, 0.48f, 170f, 0f);
    private static readonly BossAttackDefinition DefaultCrimsonCounter =
        new(BossAttackKind.BreakGrab, "架刃当身 · 绯红突刺", "DODGE or K",
            26f, 0.58f, 0.20f, 0.48f, 205f, 0f);
    private static readonly BossAttackDefinition DefaultGroundShockwave =
        new(BossAttackKind.BreakGrab, "裂地震波", "JUMP or DODGE",
            24f, 0.76f, 0.47f, 0.40f, 0f, 0f);
    private static readonly BossAttackDefinition DefaultRingArray =
        new(BossAttackKind.DelayedArea, "裁决环阵", "MOVE or DODGE",
            26f, 0.54f, 0.18f, 0f, 0f, 135f);

    [Export] public BossMoveSetConfig MoveSet { get; set; } = new();

    protected override BossPostureConfig? PostureTuning => MoveSet.Posture;

    private BossAttackDefinition FirstSlash => MoveSet.FirstSlash?.Apply(DefaultFirstSlash) ?? DefaultFirstSlash;
    private BossAttackDefinition SecondSlash => MoveSet.SecondSlash?.Apply(DefaultSecondSlash) ?? DefaultSecondSlash;
    private BossAttackDefinition CrimsonThrust => MoveSet.CrimsonThrust?.Apply(DefaultCrimsonThrust) ?? DefaultCrimsonThrust;
    private BossAttackDefinition ChargedCleave => MoveSet.ChargedCleave?.Apply(DefaultChargedCleave) ?? DefaultChargedCleave;
    private BossAttackDefinition BladeVolley => MoveSet.BladeVolley?.Apply(DefaultBladeVolley) ?? DefaultBladeVolley;
    private BossAttackDefinition BladeCounter => MoveSet.BladeCounter?.Apply(DefaultBladeCounter) ?? DefaultBladeCounter;
    private BossAttackDefinition CrimsonCounter => MoveSet.CrimsonCounter?.Apply(DefaultCrimsonCounter) ?? DefaultCrimsonCounter;
    private BossAttackDefinition GroundShockwave => MoveSet.GroundShockwave?.Apply(DefaultGroundShockwave) ?? DefaultGroundShockwave;
    private BossAttackDefinition RingArray => MoveSet.RingArray?.Apply(DefaultRingArray) ?? DefaultRingArray;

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
    private readonly List<TowerGroundHazard> _ownedHazards = new();
    private int _closeAttackIndex;
    private int _frontalHits;
    private ulong _frontalWindowStartedAt;
    private Vector2 _volleyTarget;
    private int _volleyShotsRemaining;
    private float _nextVolleyShotAt;
    private ulong _overloadEndsAt;
    private ulong _sniperShotAt;
    private int _phaseTwoAttackIndex;
    private bool _phaseOneCloseOpenerComplete;
    private bool _phaseTwoOpenerComplete;
    private bool _useCrimsonCounter;
    private int _shockwaveDirection;
    private float _arenaAnchorX;

    [Export] public float ArenaMinX { get; set; } = float.NegativeInfinity;
    [Export] public float ArenaMaxX { get; set; } = float.PositiveInfinity;
    [Export] public float ArenaGroundY { get; set; }
    [Export] public float ArenaGroundMinX { get; set; } = float.NegativeInfinity;
    [Export] public float ArenaGroundMaxX { get; set; } = float.PositiveInfinity;

    public override bool HasPosture => true;
    public int Phase { get; private set; } = 1;
    public event Action<Vector2, Vector2>? DashWarped;
    public override bool IsInvulnerable => NowMsec < _overloadEndsAt;
    public override bool DefersFrontalSkillContact => CanBladeCounter;
    private bool CanBladeCounter => !IsInvulnerable && (State is EnemyState.Idle or EnemyState.Chase || IsInLateRecovery);
    public bool IsUsingBladeVolley => (State is EnemyState.Telegraph or EnemyState.Strike) && IsAttack(BladeVolley);
    public bool IsTelegraphingGroundShockwave => State == EnemyState.Telegraph && CurrentAttack == GroundShockwave;
    public bool IsLaunchingGroundShockwave => State == EnemyState.Strike && CurrentAttack == GroundShockwave;
    public Rect2 GroundShockwaveWarning => new(
        new Vector2(ShockwaveMinX, ArenaGroundY - TowerShockwave.Height),
        new Vector2(ShockwaveMaxX - ShockwaveMinX, TowerShockwave.Height));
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

    private bool IsLungingAttack => IsAttack(FirstSlash) || IsAttack(CrimsonThrust) || IsAttack(CrimsonCounter);
    private float LeftEdge => float.IsFinite(ArenaMinX) ? ArenaMinX : _arenaAnchorX - VolleyRange / 2f;
    private float RightEdge => float.IsFinite(ArenaMaxX) ? ArenaMaxX : _arenaAnchorX + VolleyRange / 2f;
    private float ShockwaveMinX => float.IsFinite(ArenaGroundMinX) ? ArenaGroundMinX : LeftEdge - TowerShockwave.Width * 0.5f;
    private float ShockwaveMaxX => float.IsFinite(ArenaGroundMaxX) ? ArenaGroundMaxX : RightEdge + TowerShockwave.Width * 0.5f;
    private BossAttackDefinition PhaseAttack(BossAttackDefinition attack)
    {
        if (Phase == 1)
            return attack;
        return attack with
        {
            RecoverySeconds = attack.RecoverySeconds * MoveSet.PhaseTwoRecoveryMultiplier,
            ActiveSeconds = attack == BladeVolley ? MoveSet.PhaseTwoVolleyActiveSeconds : attack.ActiveSeconds
        };
    }

    private bool IsAttack(BossAttackDefinition attack) => CurrentAttack == PhaseAttack(attack);
    private bool BeginDuelAttack(BossAttackDefinition attack) => TryBeginTelegraph(PhaseAttack(attack));

    protected override void ThinkIdleOrChase()
    {
        if (TargetPlayer is not { } player || !IsInstanceValid(player))
        {
            base.ThinkIdleOrChase();
            return;
        }

        bool openerComplete = Phase == 1 ? _phaseOneCloseOpenerComplete : _phaseTwoOpenerComplete;
        if (CanStartAttack && openerComplete && IsInAttackRange(HeavyStartRange) &&
            player.ContinuousBlockSeconds > MoveSet.AntiTurtleBlockSeconds)
        {
            Velocity = Velocity with { X = 0f };
            BeginDuelAttack(CrimsonCounter);
            return;
        }

        if (CanStartAttack && Phase == 2 && Mathf.Abs(GlobalPosition.X - player.GlobalPosition.X) <= VolleyRange)
        {
            int attackIndex = _phaseTwoAttackIndex;
            _phaseTwoAttackIndex = (_phaseTwoAttackIndex + 1) % 4;
            if (attackIndex == 0)
            {
                BeginGroundShockwave(player.GlobalPosition);
                return;
            }
            if (attackIndex == 1)
            {
                Velocity = Velocity with { X = 0f };
                TryBeginTelegraph(RingArray);
                return;
            }
            if (attackIndex == 3)
            {
                _phaseTwoOpenerComplete = true;
                BeginBladeVolley(player.GlobalPosition);
                return;
            }
        }

        if (CanStartAttack && IsInAttackRange(ComboStartRange))
        {
            Velocity = Velocity with { X = 0f };
            switch (_closeAttackIndex)
            {
                case 1 when IsInAttackRange(HeavyStartRange):
                    BeginDuelAttack(ChargedCleave);
                    _closeAttackIndex = 2;
                    _phaseOneCloseOpenerComplete = true;
                    break;
                case 2:
                    BeginBladeVolley(player.GlobalPosition);
                    _closeAttackIndex = 0;
                    break;
                default:
                    BeginDuelAttack(FirstSlash);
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
        float dt = (float)GetPhysicsProcessDeltaTime();
        if (State == EnemyState.Chase && dt > 0f)
        {
            float nextX = Mathf.Clamp(GlobalPosition.X + Velocity.X * dt, LeftEdge, RightEdge);
            Velocity = Velocity with { X = (nextX - GlobalPosition.X) / dt };
        }
    }

    protected override BossAttackDefinition SelectNextAttack() => PhaseAttack(FirstSlash);

    private void BeginBladeVolley(Vector2 target)
    {
        _volleyTarget = target;
        Velocity = Velocity with { X = 0f };
        if (IsOnFloor() && GetRetreatSpeed(1f / Engine.PhysicsTicksPerSecond) != 0f)
            Velocity = Velocity with { Y = -VolleyHopSpeed };
        BeginDuelAttack(BladeVolley);
    }

    private void BeginGroundShockwave(Vector2 target)
    {
        Vector2 from = GlobalPosition;
        _shockwaveDirection = target.X >= (LeftEdge + RightEdge) * 0.5f ? 1 : -1;
        float edge = _shockwaveDirection > 0 ? LeftEdge : RightEdge;
        GlobalPosition = new Vector2(edge, ArenaGroundY - BodySize.Y * 0.5f);
        Velocity = Vector2.Zero;
        UpdateFacing();
        if (from.DistanceTo(GlobalPosition) > 24f)
            DashWarped?.Invoke(from, GlobalPosition);
        TryBeginTelegraph(GroundShockwave);
    }

    protected override float GetTelegraphHorizontalVelocity(float dt)
        => IsUsingBladeVolley && TelegraphProgress * BladeVolley.TelegraphSeconds < VolleyRetreatSeconds
            ? GetRetreatSpeed(dt) : 0f;

    private float GetRetreatSpeed(float dt)
    {
        float distanceToBoundary = Facing > 0 ? GlobalPosition.X - LeftEdge : RightEdge - GlobalPosition.X;
        float speed = Mathf.Min(VolleyRetreatSpeed, Mathf.Max(0f, distanceToBoundary) / Mathf.Max(dt, 0.001f));
        return -Facing * speed;
    }

    protected override void BeginStrike()
    {
        if (IsAttack(BladeVolley))
        {
            _volleyShotsRemaining = Phase == 2 ? 3 : 2;
            _nextVolleyShotAt = Now;
        }
        base.BeginStrike();
        if (CurrentAttack == GroundShockwave)
        {
            float firstCenter = ShockwaveMinX + TowerShockwave.Width * 0.5f;
            float lastCenter = ShockwaveMaxX - TowerShockwave.Width * 0.5f;
            float startX = _shockwaveDirection > 0 ? firstCenter : lastCenter;
            float endX = _shockwaveDirection > 0 ? lastCenter : firstCenter;
            AddHazard(new TowerShockwave(), new Vector2(startX, ArenaGroundY))
                .Launch(endX, GroundShockwave);
            _sniperShotAt = NowMsec + 350;
        }
        else if (CurrentAttack == RingArray)
        {
            PlaceRings();
            if (TargetPlayer is { } player && IsInstanceValid(player))
                FireFan(player.GlobalPosition, EnemyProjectile.DefaultEnemySpeed, 5, 0.12f);
        }
    }

    protected override void ResolveStrike()
    {
        if (CurrentAttack == GroundShockwave)
        {
            if (_sniperShotAt != 0 && NowMsec >= _sniperShotAt)
            {
                _sniperShotAt = 0;
                if (TargetPlayer is { } player && IsInstanceValid(player))
                {
                    Vector2 aim = BladeMuzzle.DirectionTo(player.GlobalPosition);
                    SpawnBlade(aim, 780f);
                    SpawnBlade(aim.Rotated(-Facing * 0.10f), 780f);
                }
            }
            return;
        }
        if (CurrentAttack == RingArray)
            return;

        if (!IsAttack(BladeVolley))
        {
            base.ResolveStrike();
            return;
        }

        if (_volleyShotsRemaining == 0 || Now < _nextVolleyShotAt)
            return;

        _volleyShotsRemaining--;
        _nextVolleyShotAt = Now + VolleyShotInterval;
        SpawnBlade(BladeAimDirection, EnemyProjectile.DefaultEnemySpeed);
    }

    private void FireFan(Vector2 target, float speed, int count, float spacing)
    {
        Vector2 aim = BladeMuzzle.DirectionTo(target);
        if (aim == Vector2.Zero)
            aim = new Vector2(Facing, 0f);
        for (int i = 0; i < count; i++)
            SpawnBlade(aim.Rotated((i - (count - 1) * 0.5f) * spacing), speed);
    }

    private void SpawnBlade(Vector2 direction, float speed)
    {
        _ownedProjectiles.RemoveAll(projectile => !IsInstanceValid(projectile) || projectile.IsConsumed);
        Vector2 origin = BladeMuzzle;
        if (direction == Vector2.Zero)
            direction = new Vector2(Facing, 0f);
        var blade = new EnemyProjectile();
        GetParent().AddChild(blade);
        blade.Initialize(origin, direction, speed, BladeVolley.Damage, this);
        _ownedProjectiles.Add(blade);
        EmitProjectileFired(new EnemyProjectileFiredCue(origin, direction, blade.Damage));
    }

    protected override bool ProcessCustomPhysicsState(float dt)
    {
        if (IsInvulnerable)
            return true;

        if (State == EnemyState.Strike && IsLungingAttack && TargetPlayer is { } player && IsInstanceValid(player))
        {
            float ahead = (player.GlobalPosition.X - GlobalPosition.X) * Facing;
            float spaceToLunge = Facing > 0 ? RightEdge - GlobalPosition.X : GlobalPosition.X - LeftEdge;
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
        if (IsAttack(BladeVolley) && _volleyShotsRemaining > 0)
            return;

        if (IsAttack(FirstSlash))
            BeginDuelAttack(SecondSlash);
        else if (IsAttack(SecondSlash))
            BeginDuelAttack(CrimsonThrust);
        else if (CurrentAttack == RingArray && TargetPlayer is { } player && IsInstanceValid(player))
        {
            Vector2 from = GlobalPosition;
            float approachX = Mathf.Clamp(player.GlobalPosition.X - Facing * 215f, LeftEdge, RightEdge);
            GlobalPosition = GlobalPosition with { X = approachX };
            SetFacing(player.GlobalPosition.X >= approachX ? 1 : -1);
            if (from.DistanceTo(GlobalPosition) > 24f)
                DashWarped?.Invoke(from, GlobalPosition);
            BeginDuelAttack(FirstSlash);
        }
        else
            base.OnStrikeEnded();
    }

    protected override void OnStrikeResolved(AttackResolution resolution)
    {
        if (resolution.Result != DefenseResult.PerfectBlocked)
            return;

        if (IsAttack(ChargedCleave))
        {
            ApplyPerfectBlockPosture(MoveSet.Posture.CleavePerfectBlockLoss);
            EnterHitstun("charged cleave parried", 0.90f);
        }
        else if (!CurrentAttack.StaggersOnPerfectBlock)
            ApplyPerfectBlockPosture();
        else
            base.OnStrikeResolved(resolution);
    }

    protected override void OnRecoverEnded()
    {
        SetNextAttackCooldown(Phase == 2 ? 0.112f : 0.14f);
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
        BeginDuelAttack(_useCrimsonCounter ? CrimsonCounter : BladeCounter);
        _useCrimsonCounter = Phase == 2 && !_useCrimsonCounter;
        EmitBladeCounterDeflected(new EnemyBladeCounterCue(GlobalPosition, Facing));
    }

    protected override void OnReset()
    {
        Phase = 1;
        _overloadEndsAt = 0;
        _phaseTwoAttackIndex = 0;
        _phaseTwoOpenerComplete = false;
        _phaseOneCloseOpenerComplete = false;
        _useCrimsonCounter = false;
        _arenaAnchorX = GlobalPosition.X;
        _closeAttackIndex = 0;
        _frontalHits = 0;
        ClearOwnedHazards();
    }

    protected override void OnDamagedPostApply(bool defeated)
    {
        if (defeated)
            ClearOwnedHazards();
        else if (Phase == 1 && Hp <= MoveSet.PhaseTwoThresholdHp)
            BeginOverload();
    }

    private void BeginOverload()
    {
        Phase = 2;
        _overloadEndsAt = NowMsec + 750;
        Velocity = Vector2.Zero;
        _frontalHits = 0;
        ClearPendingAttack();
        ClearOwnedHazards();
        ReforgePosture();
        SetState(EnemyState.Idle, "phase 2 overload pulse");
        SetNextAttackCooldown(0.75f);

        if (TargetPlayer is { } player && IsInstanceValid(player))
        {
            Vector2 offset = player.GlobalPosition - GlobalPosition;
            if (Mathf.Abs(offset.X) <= 420f && Mathf.Abs(offset.Y) < 160f)
            {
                int direction = Mathf.Abs(offset.X) > 1f ? Mathf.Sign(offset.X) : Facing;
                player.ApplyExternalHorizontalPush(direction * 540f, 0.32f);
            }
        }

        EmitOverloadPulseTriggered(new EnemyOverloadPulseCue(GlobalPosition, PhaseNumber: 2));
    }

    public override void _ExitTree()
    {
        ClearOwnedHazards();
        base._ExitTree();
    }

    protected override void OnPostureBroken() => ClearOwnedHazards();

    private void PlaceRings()
    {
        float arenaWidth = RightEdge - LeftEdge;
        float targetX = TargetPlayer is { } player && IsInstanceValid(player) ? player.GlobalPosition.X : GlobalPosition.X;
        float[] centers = [LeftEdge + arenaWidth / 6f, LeftEdge + arenaWidth / 2f, RightEdge - arenaWidth / 6f];
        System.Array.Sort(centers, (a, b) => Mathf.Abs(a - targetX).CompareTo(Mathf.Abs(b - targetX)));
        for (int i = 0; i < centers.Length; i++)
        {
            AddHazard(new TowerJudgmentRing(), new Vector2(centers[i], ArenaGroundY))
                .Arm(RingArray, (ulong)(1500 + i * 350), () => NowMsec);
        }
    }

    private THazard AddHazard<THazard>(THazard hazard, Vector2 groundPosition) where THazard : TowerGroundHazard
    {
        _ownedHazards.RemoveAll(hazard => !IsInstanceValid(hazard) || !hazard.IsActive);
        GetParent().AddChild(hazard);
        hazard.GlobalPosition = groundPosition;
        hazard.Target = TargetPlayer;
        _ownedHazards.Add(hazard);
        return hazard;
    }

    private void ClearOwnedHazards()
    {
        _sniperShotAt = 0;
        foreach (TowerGroundHazard hazard in _ownedHazards)
        {
            if (IsInstanceValid(hazard))
                hazard.Cancel();
        }
        _ownedHazards.Clear();
        foreach (EnemyProjectile blade in _ownedProjectiles)
        {
            if (IsInstanceValid(blade) && !blade.IsConsumed)
                blade.Consume();
        }
        _ownedProjectiles.Clear();
    }
}
