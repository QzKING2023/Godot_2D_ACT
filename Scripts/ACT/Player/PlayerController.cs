using System;
using System.Collections.Generic;
using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Input;
using ACTSpike.ACT.Visual;

namespace ACTSpike.ACT.Player;

/// <summary>
/// Controllable player: movement, jump, attack, dodge, block, skill dash and hitstun.
/// Physics bodies/shapes are placeholder geometry (ColorRect + simple shapes);
/// swap the "Visual" child and shape extents later for real art/collision.
/// Input edges are latched in _Process and consumed in _PhysicsProcess so they
/// survive Engine.TimeScale changes.
/// </summary>
public partial class PlayerController : CharacterBody2D
{
    private static readonly Vector2 BodySize = new(30f, 46f);
    public Rect2 CombatBodyBounds => new(GlobalPosition - BodySize * 0.5f, BodySize);
    // --- balance (exported for tuning; windows live in CombatWindowConfig) ---
    [Export] public float MoveSpeed { get; set; } = 300f;
    [Export] public float Acceleration { get; set; } = 1800f;
    [Export] public float JumpVelocity { get; set; } = -520f;
    [Export] public float Gravity { get; set; } = 1200f;
    [Export] public float DodgeSpeed { get; set; } = 700f;
    [Export] public float MaxHp { get; set; } = 100f;
    [Export] public float MaxGuard { get; set; } = 100f;
    [Export] public float GuardRegenPerSecond { get; set; } = 10f;
    [Export] public float AttackDamage { get; set; } = 1f;
    [Export] public float SkillDamage { get; set; } = 2f;

    public CombatWindowConfig Windows { get; set; } = new();
    public TimeSlowConfig TimeSlow { get; set; } = new();
    public PlayerState State { get; private set; } = PlayerState.Idle;
    public float Hp { get; private set; }
    public float Guard { get; private set; }
    public bool IsDown { get; private set; }
    public int Facing { get; private set; } = 1;
    public float ContinuousBlockSeconds => State == PlayerState.Block ? Now - _blockStateStartedAt : 0f;
    public int ComboStep { get; private set; } = 1;
    internal Func<bool>? TrySpendSkillResource { get; set; }
    public bool IsDodgeReady => Now >= _dodgeCooldownEndsAt;
    public bool IsSkillReady => Now >= _skillCooldownEndsAt;
    public PlayerVisual Visual { get; private set; } = null!;

    /// <summary>Short human-readable combat feedback line (HUD + debug log).</summary>
    public event Action<string>? CombatFeedback;
    /// <summary>Perfect dodge refunds time-slow resource; arena wires this to the manager.</summary>
    public event Action<float>? TimeResourceRefund;
    /// <summary>Read-only presentation cues for visual/audio layers (never mutate combat state).</summary>
    public event Action<PlayerAttackCue>? AttackStarted;
    public event Action<PlayerHitCue>? AttackLanded;
    public event Action<PosturePunishCue>? PosturePunished;
    public event Action<PlayerDodgeCue>? DodgeStarted;
    public event Action<PlayerDefenseCue>? DefenseResolved;
    public event Action<Vector2>? Landed;

    private readonly record struct PendingSkillContact(EnemyController Enemy, int InitialFacing);

    private Area2D _attackHitbox = null!;
    private Node2D _skillAimIndicator = null!;
    private readonly HashSet<EnemyController> _swingHit = new();
    private readonly List<PendingSkillContact> _pendingSkillContacts = new();

    // Input buffers (edges captured in _Process with timestamps, consumed in _PhysicsProcess).
    private float _jumpBufferedUntil = -10f;
    private float _attackBufferedUntil = -10f;
    private float _dodgeBufferedUntil = -10f;
    private float _skillBufferedUntil = -10f;
    private bool _skillCharging;
    private float _skillPressedAt;
    private bool IsSkillAiming => _skillCharging && Now - _skillPressedAt >= Windows.SkillAimSlowDelaySeconds;
    private bool _jumpCutAvailable;
    private PhysicsBody2D? _dropPlatform;
    private float _dropPlatformTop;
    private Vector2 _skillAim;
    private Vector2 _skillStartPosition;
    private Vector2 _skillDirection = Vector2.Right;
    private bool _dodgeStartedInAir;
    private int _dodgeDirection;
    private Vector2 _moveAxis;

    // Real-timestamp bookkeeping for perfect windows and state timers.
    private float Now => CombatClock.UnscaledNowSeconds;
    private float _stateEndsAt;
    private float _attackActiveEndsAt = -10f;
    private float _skillCooldownEndsAt = -10f;
    private float _comboExpiresAt = -10f;
    private float _dodgeCooldownEndsAt = -10f;
    private float _dodgeStartedAt = -10f;
    private float _blockStateStartedAt;
    private float _blockHeldSince = -10f;
    private float _invulnerableUntil = -10f;
    private float _mercyInvulnerableUntil = -10f;
    private float _lastOnFloorAt = -10f;
    private float _externalPushVelocityX;
    private float _externalPushDuration = 0.001f;
    private float _externalPushEndsAt = -10f;
    private ulong? _lastReportedEventMsec;
    private bool _blockWasHeld;
    private bool _wasOnFloor = true;

    public override void _Ready()
    {
        Hp = MaxHp;
        Guard = MaxGuard;
        CollisionLayer = CombatCollisionMasks.ActorBody;     // actors
        CollisionMask = CombatCollisionMasks.WorldGeometry;  // world geometry only (no body-vs-body with enemy)

        var shape = new CollisionShape2D
        {
            Shape = new RectangleShape2D { Size = BodySize },
            Name = "BodyShape"
        };
        AddChild(shape);

        Visual = new PlayerVisual { Name = "Visual" };
        AddChild(Visual);
        Visual.Bind(this);

        // Programmatic aim cue for the release-to-cast Y skill.
        _skillAimIndicator = new Node2D { Name = "SkillAimIndicator", ZIndex = 5, Visible = false };
        _skillAimIndicator.AddChild(new Line2D
        {
            Width = 3f,
            DefaultColor = RuinGeometryPalette.TelegraphNormal,
            Points = new[] { Vector2.Zero, new Vector2(48, 0) }
        });
        _skillAimIndicator.AddChild(new Polygon2D
        {
            Polygon = new[] { new Vector2(60, 0), new Vector2(45, -8), new Vector2(45, 8) },
            Color = RuinGeometryPalette.TelegraphNormal
        });
        AddChild(_skillAimIndicator);

        _attackHitbox = new Area2D
        {
            Name = "AttackHitbox", // future: swap for animated frame data
            CollisionLayer = CombatCollisionMasks.None,
            CollisionMask = CombatCollisionMasks.EnemyHurtbox,
            Monitoring = false,
            Monitorable = false
        };
        var hitShape = new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(90, 70) } };
        _attackHitbox.AddChild(hitShape);
        _attackHitbox.AddToGroup("player_attack");
        AddChild(_attackHitbox);

        SetState(PlayerState.Idle, "ready");
    }

    public override void _Process(double delta)
    {
        SampleInputs(
            ActInput.JumpPressed(),
            ActInput.AttackPressed(),
            ActInput.DodgePressed(),
            ActInput.SkillPressed(),
            ActInput.SkillHeld(),
            ActInput.MoveAxis());
    }

    internal void SampleInputs(
        bool jumpPressed,
        bool attackPressed,
        bool dodgePressed,
        bool skillPressed,
        bool skillHeld,
        Vector2 moveAxis)
    {
        float now = Now;
        float bufferUntil = Windows.InputBufferSeconds <= 0f
            ? now
            : now + Mathf.Max(0.02f, Windows.InputBufferSeconds);

        if (jumpPressed) _jumpBufferedUntil = bufferUntil;
        if (attackPressed) _attackBufferedUntil = bufferUntil;
        if (dodgePressed) _dodgeBufferedUntil = bufferUntil;
        _moveAxis = moveAxis;

        // Y is a release-to-cast skill: hold it to aim, then release to launch.
        if (skillPressed && !_skillCharging)
        {
            _skillCharging = true;
            _skillPressedAt = now;
        }
        if (_skillCharging)
        {
            _skillAim = _moveAxis;
            if (IsSkillAiming) UpdateSkillAimIndicator();
            if (!skillHeld)
            {
                _skillBufferedUntil = bufferUntil;
                _skillCharging = false;
                _skillAimIndicator.Visible = false;
            }
        }
        else
        {
            _skillAimIndicator.Visible = false;
        }
    }

    public override void _PhysicsProcess(double delta)
    {
        var dt = (float)delta;
        var now = Now;
        ConsumeLatches(now, dt);
        ApplyGravityAndMove(dt, now);
        TickTimers(now, dt);
        ApplyHitboxPolling(now);
    }

    // --- input handling / state transitions ---

    private void ConsumeLatches(float now, float dt)
    {
        if (IsDown)
        {
            ClearInputBuffers();
            _skillCharging = false;
            _skillAimIndicator.Visible = false;
            return;
        }

        if (IsOnFloor())
            _lastOnFloorAt = now;

        bool blockHeld = ActInput.BlockHeld() && IsOnFloor();

        // Priority while locked: hitstun/attack/dodge/skill finish before new actions.
        bool locked = State is PlayerState.Hitstun or PlayerState.Attack
            or PlayerState.Dodge or PlayerState.Skill;

        if (State == PlayerState.Attack && now >= _attackActiveEndsAt)
            _attackHitbox.Monitoring = false;

        if (locked && now >= _stateEndsAt)
        {
            if (State == PlayerState.Attack)
                _attackHitbox.Monitoring = false;
            else if (State == PlayerState.Dodge)
                Velocity = _dodgeStartedInAir
                    ? new Vector2(_dodgeDirection * MoveSpeed, 0f)
                    : Vector2.Zero;
            else if (State == PlayerState.Skill)
            {
                FlushPendingSkillContacts();
                _attackHitbox.Monitoring = false;
                Velocity = Vector2.Zero;
            }
            SetState(IsOnFloor() ? PlayerState.Idle : PlayerState.Jump, "action window ended");
            locked = false;
        }

        if (!locked && _moveAxis.X != 0f)
            Facing = _moveAxis.X > 0f ? 1 : -1;
        if (State != PlayerState.Attack && now > _comboExpiresAt)
            ComboStep = 1;

        bool inAttackRecovery = State == PlayerState.Attack && now >= _attackActiveEndsAt && now < _stateEndsAt;
        bool canCoyoteJump = State != PlayerState.Jump && now - _lastOnFloorAt <= Windows.CoyoteTimeSeconds;
        bool actionStarted = false;

        if (!locked)
        {
            if (now <= _skillBufferedUntil && IsSkillReady)
            {
                _skillBufferedUntil = -10f;
                actionStarted = TryBeginSkill(now);
            }
            else if (now <= _dodgeBufferedUntil && IsDodgeReady)
            {
                _dodgeBufferedUntil = -10f;
                BeginDodge(now);
                actionStarted = true;
            }
            else if (now <= _attackBufferedUntil)
            {
                _attackBufferedUntil = -10f;
                BeginAttack(now);
                actionStarted = true;
            }
            else if (now <= _jumpBufferedUntil && (IsOnFloor() || canCoyoteJump))
            {
                _jumpBufferedUntil = -10f;
                _lastOnFloorAt = -10f;
                BeginJump();
                actionStarted = true;
            }
        }
        else if (inAttackRecovery)
        {
            if (now <= _skillBufferedUntil && IsSkillReady)
            {
                _skillBufferedUntil = -10f;
                actionStarted = TryBeginSkill(now);
            }
            else if (now <= _dodgeBufferedUntil && IsDodgeReady)
            {
                _dodgeBufferedUntil = -10f;
                BeginDodge(now);
                actionStarted = true;
            }
        }

        // Block is a hold state; track when the hold began (perfect-window anchor).
        bool canEnterBlock = !actionStarted &&
                             (State is PlayerState.Idle or PlayerState.Move || inAttackRecovery);
        if (blockHeld && canEnterBlock)
        {
            if (State == PlayerState.Attack)
            {
                _attackHitbox.Monitoring = false;
                _pendingSkillContacts.Clear();
                _stateEndsAt = -10f;
            }
            if (!_blockWasHeld) _blockHeldSince = now;
            SetState(PlayerState.Block, "block held");
        }
        else if (State == PlayerState.Block && !blockHeld)
        {
            SetState(IsOnFloor() ? PlayerState.Idle : PlayerState.Jump, "block released");
        }
        _blockWasHeld = blockHeld;

        if (Windows.InputBufferSeconds <= 0f)
            ClearInputBuffers();
    }

    private void BeginAttack(float now)
    {
        ComboStep = now <= _comboExpiresAt ? ComboStep % 3 + 1 : 1;
        bool finisher = ComboStep == 3;
        float active = finisher ? Windows.ComboFinisherActiveSeconds : Windows.AttackActiveSeconds;
        float recovery = finisher ? Windows.ComboFinisherRecoverySeconds : Windows.AttackRecoverySeconds;
        _attackActiveEndsAt = now + active;
        _stateEndsAt = _attackActiveEndsAt + recovery;
        _comboExpiresAt = _stateEndsAt + Windows.ComboChainWindowSeconds;
        if (ComboStep == 1 && IsOnFloor())
            Velocity = Velocity with { X = Facing * 180f };
        _swingHit.Clear();
        _pendingSkillContacts.Clear();
        _attackHitbox.Position = new Vector2(Facing * 55f, 0);
        _attackHitbox.Monitoring = true;
        SetState(PlayerState.Attack, "attack");
        AttackStarted?.Invoke(new PlayerAttackCue(
            IsSkill: false,
            Origin: GlobalPosition,
            Direction: new Vector2(Facing, 0f),
            DurationSeconds: active,
            ComboStep: ComboStep));
    }

    private void BeginDodge(float now)
    {
        _attackHitbox.Monitoring = false;
        _pendingSkillContacts.Clear();
        _stateEndsAt = now + Windows.DodgeSeconds;
        _dodgeCooldownEndsAt = _stateEndsAt + Windows.DodgeCooldownSeconds;
        _dodgeStartedAt = now;
        _invulnerableUntil = now + Windows.DodgeSeconds;
        _dodgeStartedInAir = !IsOnFloor();
        // Ground dodge is forward-only. Air dodge may reverse direction, but only
        // through the front/back axis relative to the current facing.
        int dir = Facing;
        if (!IsOnFloor() && _moveAxis.X != 0 && Mathf.Sign(_moveAxis.X) != Facing)
            dir = -Facing;
        Facing = dir;
        _dodgeDirection = dir;
        Velocity = new Vector2(dir * DodgeSpeed, 0f);
        SetState(PlayerState.Dodge, "dodge");
        DodgeStarted?.Invoke(new PlayerDodgeCue(
            Origin: GlobalPosition,
            Direction: dir,
            StartedInAir: _dodgeStartedInAir,
            DurationSeconds: Windows.DodgeSeconds));
    }

    private bool TryBeginSkill(float now)
    {
        if (TrySpendSkillResource?.Invoke() == false)
        {
            CombatFeedback?.Invoke("时缓能量不足，无法释放穿心线");
            return false;
        }

        _stateEndsAt = now + Windows.SkillSeconds;
        _skillCooldownEndsAt = _stateEndsAt + Mathf.Max(0f, Windows.SkillCooldownSeconds);
        _invulnerableUntil = now + Windows.SkillSeconds;
        Vector2 dir = _skillAim.LengthSquared() > 0.15f
            ? _skillAim.Normalized()
            : new Vector2(Facing, 0f);
        if (Mathf.Abs(dir.X) > 0.01f)
            Facing = dir.X > 0 ? 1 : -1;
        // Y skill follows the full aim vector: keyboard gives 8 directions,
        // while an analog stick preserves its continuous 360-degree angle.
        // Gravity remains suspended for the duration of the skill.
        _skillStartPosition = GlobalPosition;
        _skillDirection = dir;
        Velocity = dir * Windows.SkillSpeed;
        _swingHit.Clear();
        _pendingSkillContacts.Clear();
        _attackHitbox.Position = Vector2.Zero;
        _attackHitbox.Monitoring = true;
        SetState(PlayerState.Skill, $"skill dash ({dir.X:0.00},{dir.Y:0.00})");
        AttackStarted?.Invoke(new PlayerAttackCue(
            IsSkill: true,
            Origin: GlobalPosition,
            Direction: dir,
            DurationSeconds: Windows.SkillSeconds));
        return true;
    }

    private void BeginJump()
    {
        _jumpCutAvailable = true;
        Velocity = Velocity with { Y = JumpVelocity };
        if (_moveAxis.Y > 0.5f && IsOnFloor())
        {
            for (int i = 0; i < GetSlideCollisionCount(); i++)
            {
                KinematicCollision2D contact = GetSlideCollision(i);
                if (contact.GetNormal().Y > -0.7f ||
                    contact.GetCollider() is not PhysicsBody2D platform ||
                    contact.GetColliderShape() is not CollisionShape2D { OneWayCollision: true })
                    continue;

                _dropPlatform = platform;
                _dropPlatformTop = contact.GetPosition().Y;
                AddCollisionExceptionWith(platform);
                Position += new Vector2(0f, 2.5f);
                Velocity = Velocity with { Y = 60f };
                _jumpCutAvailable = false;
                break;
            }
        }
        SetState(PlayerState.Jump, "jump");
    }

    private void ClearDropPlatform()
    {
        if (IsInstanceValid(_dropPlatform))
            RemoveCollisionExceptionWith(_dropPlatform);
        _dropPlatform = null;
    }

    private void UpdateSkillAimIndicator()
    {
        Vector2 direction = _skillAim.LengthSquared() > 0.15f
            ? _skillAim.Normalized()
            : new Vector2(Facing, 0f);
        _skillAimIndicator.Rotation = direction.Angle();
        _skillAimIndicator.Visible = true;
    }

    /// <summary>
    /// Applies a zero-damage external horizontal knockback impulse (e.g., Boss Phase 2 overload pulse)
    /// that is not swallowed by ground movement speed resets.
    /// </summary>
    public void ApplyExternalHorizontalPush(float velocityX, float durationSeconds)
    {
        if (IsDown || durationSeconds <= 0f || Mathf.IsZeroApprox(velocityX))
            return;

        _externalPushVelocityX = velocityX;
        _externalPushDuration = durationSeconds;
        _externalPushEndsAt = Now + durationSeconds;
        Velocity = Velocity with { X = velocityX };
    }

    private void ApplyGravityAndMove(float dt, float now)
    {
        float timeScale = Mathf.Clamp((float)Engine.TimeScale, 0.05f, 1f);
        float invScale = 1f / timeScale;
        float playerDt = dt * invScale;
        bool externalPushActive = now < _externalPushEndsAt &&
                                  State is not (PlayerState.Dodge or PlayerState.Skill);

        if (_jumpCutAvailable && State == PlayerState.Jump && !ActInput.JumpHeld())
        {
            _jumpCutAvailable = false;
            if (Velocity.Y < -140f)
                Velocity = Velocity with { Y = Velocity.Y * 0.52f };
        }

        if (State == PlayerState.Dodge)
            Velocity = Velocity with { Y = 0f };
        else if (State != PlayerState.Skill && !IsOnFloor())
            Velocity = Velocity with { Y = Velocity.Y + Gravity * playerDt };

        if (externalPushActive)
        {
            float remainingRatio = Mathf.Clamp((_externalPushEndsAt - now) / _externalPushDuration, 0.25f, 1f);
            Velocity = Velocity with { X = _externalPushVelocityX * remainingRatio };
        }
        else if (!IsOnFloor() && State is not (PlayerState.Dodge or PlayerState.Skill))
        {
            Velocity = Velocity with
            {
                X = Mathf.MoveToward(Velocity.X, _moveAxis.X * MoveSpeed, Acceleration * 0.65f * playerDt)
            };
        }
        else
        {
            switch (State)
            {
                case PlayerState.Dodge:
                case PlayerState.Skill:
                    break; // velocity is driven by the action
                case PlayerState.Attack:
                case PlayerState.Hitstun:
                case PlayerState.Block:
                    Velocity = Velocity with { X = Mathf.MoveToward(Velocity.X, 0, Acceleration * playerDt) };
                    break;
                default:
                    // Ground movement slows only after the quick-release window.
                    if (IsOnFloor())
                    {
                        float speedScale = IsSkillAiming ? 0.25f : 1f;
                        Velocity = Velocity with { X = _moveAxis.X * MoveSpeed * speedScale };
                    }
                    if (State == PlayerState.Idle && Mathf.Abs(Velocity.X) > 10f)
                        SetState(PlayerState.Move, "moving");
                    else if (State == PlayerState.Move && Mathf.Abs(Velocity.X) <= 10f && _moveAxis.X == 0)
                        SetState(PlayerState.Idle, "stopped");
                    break;
            }
        }
        Vector2 logicalVelocity = Velocity;
        Velocity = logicalVelocity * invScale;
        MoveAndSlide();
        Velocity = Velocity / invScale;
        bool onFloor = IsOnFloor();
        if (_dropPlatform is not null &&
            (onFloor || CombatBodyBounds.Position.Y >= _dropPlatformTop))
            ClearDropPlatform();
        if (onFloor && !(State == PlayerState.Jump && Velocity.Y < 0f))
            _lastOnFloorAt = now;
        if (State == PlayerState.Jump && onFloor && Velocity.Y >= 0f)
            SetState(Mathf.Abs(Velocity.X) > 10f ? PlayerState.Move : PlayerState.Idle, "landed");
        if (!_wasOnFloor && onFloor)
            Landed?.Invoke(GlobalPosition);
        _wasOnFloor = onFloor;
    }

    private void TickTimers(float now, float dt)
    {
        float timeScale = Mathf.Clamp((float)Engine.TimeScale, 0.05f, 1f);
        float invScale = 1f / timeScale;
        float playerDt = dt * invScale;
        if (_attackHitbox.Monitoring &&
            ((State == PlayerState.Attack && now >= _attackActiveEndsAt) ||
             (State == PlayerState.Skill && now >= _stateEndsAt) ||
             State is not (PlayerState.Attack or PlayerState.Skill)))
        {
            _attackHitbox.Monitoring = false; // active window over
        }
        if (State != PlayerState.Block)
            Guard = Mathf.Min(MaxGuard, Guard + GuardRegenPerSecond * playerDt);
    }

    private void ApplyHitboxPolling(float now)
    {
        if (!_attackHitbox.Monitoring) return;

        bool isSkill = State == PlayerState.Skill;
        foreach (var area in _attackHitbox.GetOverlappingAreas())
        {
            if (!area.IsInGroup("enemy_hurtbox")) continue;
            if (area.GetParent() is not EnemyController enemy || _swingHit.Contains(enemy)) continue;

            if (isSkill)
            {
                bool hasPending = TryGetPendingSkillContact(enemy, out PendingSkillContact pending);
                int referenceFacing = hasPending ? pending.InitialFacing : enemy.Facing;
                if (ShouldDeferFrontalSkillContact(enemy, referenceFacing))
                {
                    if (!hasPending)
                        _pendingSkillContacts.Add(new PendingSkillContact(enemy, referenceFacing));
                }
                else
                {
                    if (hasPending)
                        RemovePendingSkillContact(enemy);
                    ResolveSkillHitOnEnemy(enemy, referenceFacing);
                }
            }
            else
            {
                _swingHit.Add(enemy);
                var hit = new EnemyHitContext(
                    Damage: AttackDamage * (ComboStep == 3 ? Windows.ComboFinisherDamageMultiplier : 1f),
                    AttackerOrigin: GlobalPosition,
                    MotionDirection: new Vector2(Facing, 0f),
                    SlashPostureBonus: ComboStep == 3 ? Windows.ComboFinisherPostureBonus : ComboStep == 2 ? 2f : 0f);
                DispatchHitToEnemy(enemy, hit);
            }
        }

        if (isSkill && _pendingSkillContacts.Count > 0)
            ResolveCrossedPendingSkillContacts();
    }

    private bool ShouldDeferFrontalSkillContact(EnemyController enemy, int referenceFacing)
        => enemy.DefersFrontalSkillContact &&
           !EnemyHitContext.IsOnBackSide(_skillStartPosition.X, enemy.GlobalPosition.X, referenceFacing) &&
           !EnemyHitContext.HasCrossedHorizontalCenterline(_skillStartPosition.X, GlobalPosition.X, enemy.GlobalPosition.X, referenceFacing);

    private bool TryGetPendingSkillContact(EnemyController enemy, out PendingSkillContact pending)
    {
        for (int i = 0; i < _pendingSkillContacts.Count; i++)
        {
            if (ReferenceEquals(_pendingSkillContacts[i].Enemy, enemy))
            {
                pending = _pendingSkillContacts[i];
                return true;
            }
        }
        pending = default;
        return false;
    }

    private void RemovePendingSkillContact(EnemyController enemy)
    {
        for (int i = _pendingSkillContacts.Count - 1; i >= 0; i--)
        {
            if (ReferenceEquals(_pendingSkillContacts[i].Enemy, enemy))
                _pendingSkillContacts.RemoveAt(i);
        }
    }

    private void ResolveCrossedPendingSkillContacts()
    {
        for (int i = _pendingSkillContacts.Count - 1; i >= 0; i--)
        {
            PendingSkillContact pending = _pendingSkillContacts[i];
            EnemyController enemy = pending.Enemy;
            if (!GodotObject.IsInstanceValid(enemy) || enemy.IsDefeated || _swingHit.Contains(enemy))
            {
                _pendingSkillContacts.RemoveAt(i);
                continue;
            }

            bool crossed = EnemyHitContext.HasCrossedHorizontalCenterline(
                _skillStartPosition.X,
                GlobalPosition.X,
                enemy.GlobalPosition.X,
                pending.InitialFacing);
            if (!enemy.DefersFrontalSkillContact || crossed)
            {
                _pendingSkillContacts.RemoveAt(i);
                ResolveSkillHitOnEnemy(enemy, pending.InitialFacing);
            }
        }
    }

    private void FlushPendingSkillContacts()
    {
        if (_pendingSkillContacts.Count == 0) return;
        for (int i = 0; i < _pendingSkillContacts.Count; i++)
        {
            PendingSkillContact pending = _pendingSkillContacts[i];
            EnemyController enemy = pending.Enemy;
            if (!GodotObject.IsInstanceValid(enemy) || enemy.IsDefeated || _swingHit.Contains(enemy))
                continue;
            ResolveSkillHitOnEnemy(enemy, pending.InitialFacing);
        }
        _pendingSkillContacts.Clear();
    }

    private void ResolveSkillHitOnEnemy(EnemyController enemy, int referenceFacing)
    {
        _swingHit.Add(enemy);
        bool enteredFromBack = EnemyHitContext.IsOnBackSide(_skillStartPosition.X, enemy.GlobalPosition.X, referenceFacing);
        bool crossedCenterline = EnemyHitContext.HasCrossedHorizontalCenterline(
            _skillStartPosition.X,
            GlobalPosition.X,
            enemy.GlobalPosition.X,
            referenceFacing);
        Vector2 origin = enteredFromBack ? _skillStartPosition : GlobalPosition;
        var hit = new EnemyHitContext(
            Damage: SkillDamage,
            AttackerOrigin: origin,
            MotionDirection: _skillDirection,
            IsDirectionalSkill: true,
            CrossedTargetCenterline: crossedCenterline);
        DispatchHitToEnemy(enemy, hit);
    }

    private void DispatchHitToEnemy(EnemyController enemy, in EnemyHitContext hit)
    {
        bool punishCandidate = enemy.IsBoss && enemy.IsPostureBroken && (hit.IsDirectionalSkill || ComboStep == 3);
        EnemyHitOutcome outcome = enemy.TakeHit(hit, out float resolvedDamage);
        if (outcome == EnemyHitOutcome.Damaged)
        {
            AttackLanded?.Invoke(new PlayerHitCue(hit.IsDirectionalSkill, resolvedDamage, enemy.GlobalPosition));
            if (punishCandidate && resolvedDamage > hit.Damage && enemy.TryClaimPosturePunish())
                PosturePunished?.Invoke(new PosturePunishCue(enemy.GlobalPosition, resolvedDamage));
            EmitFeedback($"{(hit.IsDirectionalSkill ? "Skill" : "Attack")} hit enemy (-{resolvedDamage:0})");
        }
        else if (outcome == EnemyHitOutcome.Deflected)
        {
            EmitFeedback(enemy.IsFrontalDefenseActive ? "Shield deflected attack" : "Attack deflected");
        }
    }

    // --- combat intake: enemy strikes come through here ---

    /// <summary>Snapshot for CombatResolver; timestamps in real seconds.</summary>
    public DefenseSnapshot BuildDefenseSnapshot()
    {
        var now = Now;
        return new DefenseSnapshot(
            IsDodging: State == PlayerState.Dodge && now < _stateEndsAt,
            DodgeStartedAtSec: _dodgeStartedAt,
            IsBlocking: State == PlayerState.Block,
            BlockHeldSinceSec: _blockHeldSince,
            IsInvulnerable: (now < _invulnerableUntil && State == PlayerState.Skill) ||
                            (State == PlayerState.Hitstun && !IsDown && now < _mercyInvulnerableUntil),
            NowSec: now);
    }

    public bool TryReceiveEnemyAttack(float incomingDamage, out AttackResolution resolution)
        => TryReceiveEnemyAttack(incomingDamage, BossAttackKind.Normal, AttackDeliveryKind.Melee, out resolution);

    public bool TryReceiveEnemyAttack(float incomingDamage, BossAttackKind attackKind, out AttackResolution resolution)
        => TryReceiveEnemyAttack(incomingDamage, attackKind, AttackDeliveryKind.Melee, out resolution);

    public bool TryReceiveEnemyAttack(
        float incomingDamage,
        BossAttackKind attackKind,
        AttackDeliveryKind deliveryKind,
        out AttackResolution resolution,
        string attackName = "普通攻击")
        => TryReceiveEnemyAttack(incomingDamage, attackKind, deliveryKind, out resolution, 1f, true, attackName);

    public bool TryReceiveEnemyAttack(in BossAttackDefinition attack, out AttackResolution resolution)
        => TryReceiveEnemyAttack(attack.Damage, attack.Kind, AttackDeliveryKind.Melee, out resolution,
            attack.GuardDamageMultiplier, attack.StaggersOnPerfectBlock, attack.Name);

    private bool TryReceiveEnemyAttack(
        float incomingDamage,
        BossAttackKind attackKind,
        AttackDeliveryKind deliveryKind,
        out AttackResolution resolution,
        float guardDamageMultiplier,
        bool staggersOnPerfectBlock,
        string attackName)
    {
        var snapshot = BuildDefenseSnapshot();
        resolution = CombatResolver.Resolve(snapshot, incomingDamage, Windows, TimeSlow, attackKind, deliveryKind,
            guardDamageMultiplier, staggersOnPerfectBlock);
        ApplyResolution(incomingDamage, attackKind, deliveryKind, resolution, snapshot.IsBlocking, attackName);
        return resolution.Result != DefenseResult.Hit; // false = clean hit landed
    }

    private void ApplyResolution(
        float incomingDamage,
        BossAttackKind attackKind,
        AttackDeliveryKind deliveryKind,
        in AttackResolution resolution,
        bool wasBlocking,
        string attackName)
    {
        float hpBefore = Hp;
        bool guardBroken = false;
        switch (resolution.Result)
        {
            case DefenseResult.PerfectDodged:
                TimeResourceRefund?.Invoke(resolution.TimeResourceRefund);
                EmitFeedback($"PERFECT DODGE (+{resolution.TimeResourceRefund:0} time)");
                break;
            case DefenseResult.Dodged:
                EmitFeedback("dodged");
                break;
            case DefenseResult.Invulnerable:
                EmitFeedback(State == PlayerState.Hitstun ? "hitstun mercy i-frames" : "skill i-frames");
                break;
            case DefenseResult.PerfectBlocked:
                EmitFeedback(resolution.ProjectileReflected
                    ? "PERFECT BLOCK (projectile reflected)"
                    : resolution.EnemyStaggered ? "PERFECT BLOCK (enemy staggered)" : "PERFECT BLOCK (blade clash)");
                break;
            case DefenseResult.Blocked:
                Guard = Mathf.Max(0, Guard - resolution.DamageToGuard);
                Hp = Mathf.Max(0, Hp - resolution.DamageToHp);
                if (Guard <= 0)
                {
                    guardBroken = true;
                    EnterHitstun("GUARD BREAK");
                }
                else
                {
                    EmitFeedback($"blocked (chip -{resolution.DamageToHp:0})");
                }
                break;
            default:
                Hp = Mathf.Max(0, Hp - resolution.DamageToHp);
                EnterHitstun($"hit -{resolution.DamageToHp:0}");
                if (!IsDown)
                    _mercyInvulnerableUntil = Now + Mathf.Max(0f, Windows.MercyInvulnerableSeconds);
                break;
        }

        DefenseResolved?.Invoke(new PlayerDefenseCue(
            Result: resolution.Result,
            AttackKind: attackKind,
            IncomingDamage: incomingDamage,
            DamageToHp: hpBefore - Hp,
            DamageToGuard: resolution.DamageToGuard,
            GuardBroken: guardBroken,
            IsDown: IsDown,
            Position: GlobalPosition,
            DeliveryKind: deliveryKind,
            ProjectileReflected: resolution.ProjectileReflected,
            IsBladeClash: resolution.Result == DefenseResult.PerfectBlocked && deliveryKind == AttackDeliveryKind.Melee &&
                !resolution.EnemyStaggered,
            WasBlocking: wasBlocking,
            AttackName: attackName));
    }

    private void EnterHitstun(string reason)
    {
        _stateEndsAt = Now + Windows.HitstunSeconds;
        _attackHitbox.Monitoring = false;
        _pendingSkillContacts.Clear();
        SetState(PlayerState.Hitstun, reason);
        if (Hp <= 0 && !IsDown)
        {
            IsDown = true;
            _mercyInvulnerableUntil = -10f;
            EmitFeedback("PLAYER DOWN");
        }
    }

    public void ResetTo(Vector2 position)
    {
        Position = position;
        Velocity = Vector2.Zero;
        Hp = MaxHp;
        ResetTransientCombatState();
        _wasOnFloor = true;
        SetState(PlayerState.Idle, "round reset");
    }

    public void RestoreHp(float hp)
    {
        Hp = Mathf.Clamp(hp, 1f, MaxHp);
        ResetTransientCombatState();
        SetState(PlayerState.Idle, "scene transition");
    }

    private void ResetTransientCombatState()
    {
        Guard = MaxGuard;
        IsDown = false;
        _attackHitbox.Monitoring = false;
        _swingHit.Clear();
        _pendingSkillContacts.Clear();
        _stateEndsAt = -10f;
        _attackActiveEndsAt = -10f;
        _skillCooldownEndsAt = -10f;
        _dodgeCooldownEndsAt = -10f;
        ComboStep = 1;
        _comboExpiresAt = -10f;
        _jumpCutAvailable = false;
        ClearDropPlatform();
        _invulnerableUntil = -10f;
        _mercyInvulnerableUntil = -10f;
        _lastOnFloorAt = -10f;
        _externalPushVelocityX = 0f;
        _externalPushEndsAt = -10f;
        _skillCharging = false;
        if (_skillAimIndicator is not null)
            _skillAimIndicator.Visible = false;
        ClearInputBuffers();
    }

    private void ClearInputBuffers()
    {
        _jumpBufferedUntil = -10f;
        _attackBufferedUntil = -10f;
        _dodgeBufferedUntil = -10f;
        _skillBufferedUntil = -10f;
    }

    private void SetState(PlayerState next, string reason)
    {
        if (State == next) return;
        if (State == PlayerState.Hitstun && next != PlayerState.Hitstun)
            _mercyInvulnerableUntil = -10f;
        if (next == PlayerState.Block)
            _blockStateStartedAt = Now;
        if (next is PlayerState.Block or PlayerState.Hitstun)
        {
            ComboStep = 1;
            _comboExpiresAt = -10f;
        }
        GD.Print($"[Player] {State} -> {next} ({reason})");
        State = next;
    }

    private void EmitFeedback(string message)
    {
        // Rate-limit identical spam within 100ms only; combat events are sparse by design.
        ulong msec = CombatClock.UnscaledNowMsec;
        if (_lastReportedEventMsec is { } lastMsec && msec - lastMsec < 100) return;
        _lastReportedEventMsec = msec;
        GD.Print($"[Combat] {message}");
        CombatFeedback?.Invoke(message);
    }
}
