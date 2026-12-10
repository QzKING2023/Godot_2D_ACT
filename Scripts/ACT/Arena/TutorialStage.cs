using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Input;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;

namespace ACTSpike.ACT.Arena;

public enum TutorialKind { Movement, Attack, Skill, Defense, Dodge, PerfectDefense, TimeSlow, Combat, DelayedArea }

public partial class TutorialStage : Node2D
{
    [Export] public TutorialKind Kind { get; set; } = TutorialKind.Movement;
    [Export] public string NextScene { get; set; } = "res://Scenes/Tutorial/Attack.tscn";

    private const float FloorY = 560f;
    private static readonly Vector2 PracticeMuzzle = new(1080f, FloorY - 23f);
    private const float SkillWaypointX = 900f;
    private const float SkillWaypointHalfWidth = 36f;
    private const float SkillWaypointHeight = 148f;
    private const string SkillWaypointId = "SkillWaypoint";
    private PlayerController _player = null!;
    private TimeSlowManager _timeSlow = null!;
    private StageEnemyRoster _roster = null!;
    private CombatHud _hud = null!;
    private RuinEnvironmentLayer _environment = null!;
    private EnemyController? _enemy;
    private Camera2D _camera = null!;
    private bool _moved;
    private int _attackHits;
    private bool _timeSlowUsed;
    private bool _combatCleared;
    private int _blockCount;
    private int _dodgeCount;
    private int _areaEvasions;
    private bool _trackingAreaStrike;
    private bool _areaStrikeHit;
    private EnemyState _lastEnemyState;
    private int _skillUses;
    private bool _skillWaypointPassed;
    private Vector2 _lastPlayerPosition;
    private bool _perfectBlock;
    private bool _perfectDodge;
    private PlayerState _lastState;
    private bool _jumpSeen;
    private bool _completed;
    private bool _defeatReported;
    private float _nextPracticeShotAt;
    private float? _slowObservationStartedAt;
    private EnemyProjectile? _practiceShot;

    public override void _Ready()
    {
        ProcessPhysicsPriority = 1;
        _environment = new RuinEnvironmentLayer
        {
            Name = "RuinEnvironment",
            Theme = RuinStageTheme.Tutorial
        };
        AddChild(_environment);
        _environment.AddFacetedStaticBody(this, new Rect2(0f, FloorY, 1280f, 160f));
        _environment.AddFacetedStaticBody(this, new Rect2(0f, 0f, 40f, 720f), drawLitTopEdge: false);
        _environment.AddFacetedStaticBody(this, new Rect2(1240f, 0f, 40f, 720f), drawLitTopEdge: false);

        _timeSlow = new TimeSlowManager { Name = "TimeSlowManager", Config = CombatConfigLoader.LoadTimeSlow() };
        AddChild(_timeSlow);
        float playerSpawnX = Kind == TutorialKind.DelayedArea ? 520f : 260f;
        _player = new PlayerController { Name = "Player", Position = new Vector2(playerSpawnX, FloorY - 23f), Windows = CombatConfigLoader.LoadWindows(), TimeSlow = _timeSlow.Config };
        AddChild(_player);

        _lastState = _player.State;
        _lastPlayerPosition = _player.GlobalPosition;
        if (Kind == TutorialKind.Skill)
        {
            _environment.AddGate(SkillWaypointId, new Vector2(SkillWaypointX, FloorY), RuinGateState.Active);
            _player.AttackStarted += OnAttackStarted;
        }

        if (Kind is TutorialKind.Attack or TutorialKind.Defense or TutorialKind.Dodge or
            TutorialKind.PerfectDefense or TutorialKind.Combat or TutorialKind.DelayedArea)
        {
            _enemy = new TrainingTarget
            {
                Position = new Vector2(650f, FloorY - 50f),
                MaxHp = Kind == TutorialKind.Combat ? 3f : 99f,
                IncludeDelayedAreaInCycle = Kind == TutorialKind.Combat,
                FixedAttackKind = Kind switch
                {
                    TutorialKind.Defense => BossAttackKind.Normal,
                    TutorialKind.Dodge => BossAttackKind.BreakGrab,
                    TutorialKind.DelayedArea => BossAttackKind.DelayedArea,
                    _ => null
                }
            };
            AddChild(_enemy);
            _enemy.Bind(_player, _player.Windows);
            if (Kind == TutorialKind.DelayedArea)
            {
                _lastEnemyState = _enemy.State;
                _enemy.TelegraphStarted += OnTelegraphStarted;
            }
        }

        if (Kind == TutorialKind.TimeSlow)
            AddChild(new PracticeLauncherVisual { Position = PracticeMuzzle });

        _roster = StageRuntimeWiring.AttachEnemyRoster(this, _timeSlow, _enemy);

        _camera = new Camera2D { Position = new Vector2(380, -80), LimitLeft = 0, LimitTop = 0, LimitRight = 1280, LimitBottom = 720 };
        _player.AddChild(_camera);
        _environment.Camera = _camera;

        _hud = StageRuntimeWiring.MountStagePresentationAndHud(
            this,
            _player,
            _roster,
            _timeSlow,
            _camera,
            GoalText());
        _hud.KeyPrompts = KeyPromptsFor(Kind);
        ActInput.ActiveDeviceChanged += OnActiveDeviceChanged;

        _player.AttackLanded += OnAttackLanded;
        _player.DefenseResolved += OnDefenseResolved;
    }

    public override void _Process(double delta)
    {
        if (StageRuntimeWiring.HandleResetIfRequested(this, _timeSlow))
            return;
        if (_player.IsDown && !_defeatReported)
        {
            _defeatReported = true;
            _hud.ArenaMessage = StageRuntimeWiring.FormatDefeatMessage();
        }
        if (_completed || _player.IsDown) return;
        if (Kind == TutorialKind.Movement && ActInput.MoveAxis().X != 0) _moved = true;
        if (Kind == TutorialKind.Movement &&
            (ActInput.JumpPressed() || (_player.State == Core.PlayerState.Jump && _player.Velocity.Y < -20f)))
        {
            _jumpSeen = true;
        }
        if (Kind == TutorialKind.TimeSlow)
            UpdateTimeSlowExercise();
        if ((Kind == TutorialKind.Defense || Kind == TutorialKind.PerfectDefense) && _player.State == PlayerState.Block && _lastState != PlayerState.Block)
            _blockCount++;
        if ((Kind == TutorialKind.Dodge || Kind == TutorialKind.PerfectDefense) && _player.State == PlayerState.Dodge && _lastState != PlayerState.Dodge)
            _dodgeCount++;
        if (Kind == TutorialKind.Combat && _enemy is { IsDefeated: true } && _roster.AliveCount == 0)
            _combatCleared = true;
        _lastState = _player.State;
        if (IsComplete()) Complete();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (Kind == TutorialKind.Skill)
            TrackSkillWaypoint(_player.GlobalPosition, _player.State);

        if (Kind == TutorialKind.DelayedArea && !_completed && _enemy is { } enemy)
        {
            EnemyState state = enemy.State;
            if (_lastEnemyState == EnemyState.Strike && state != EnemyState.Strike)
            {
                if (state == EnemyState.Recover && _trackingAreaStrike && !_areaStrikeHit && !_player.IsDown)
                    _areaEvasions++;
                _trackingAreaStrike = false;
            }
            _lastEnemyState = state;
        }
    }

    public override void _ExitTree()
    {
        ActInput.ActiveDeviceChanged -= OnActiveDeviceChanged;
        if (_enemy is not null)
            _enemy.TelegraphStarted -= OnTelegraphStarted;
        _player.AttackStarted -= OnAttackStarted;
        _player.AttackLanded -= OnAttackLanded;
        _player.DefenseResolved -= OnDefenseResolved;
    }

    private void UpdateTimeSlowExercise()
    {
        float worldNow = CombatClock.WorldNowSeconds;
        if (worldNow >= _nextPracticeShotAt)
        {
            _nextPracticeShotAt = worldNow + 1.35f;
            _practiceShot = new EnemyProjectile { Name = "TimeSlowPracticeShot" };
            AddChild(_practiceShot);
            _practiceShot.Initialize(PracticeMuzzle, Vector2.Left, 750f, 4f);
        }

        if (!_timeSlow.Active || !IsInstanceValid(_practiceShot) || _practiceShot!.IsConsumed)
        {
            _slowObservationStartedAt = null;
            return;
        }

        float now = CombatClock.UnscaledNowSeconds;
        _slowObservationStartedAt ??= now;
        _timeSlowUsed |= now - _slowObservationStartedAt.Value >= 0.4f;
    }

    internal void TrackSkillWaypoint(Vector2 current, PlayerState state)
    {
        if (!_skillWaypointPassed && state == PlayerState.Skill &&
            CrossesSkillWaypoint(_lastPlayerPosition, current))
        {
            _skillWaypointPassed = true;
            _environment.SetGateState(SkillWaypointId, RuinGateState.Unlocked);
            QueueRedraw();
        }
        _lastPlayerPosition = current;
    }

    internal static bool CrossesSkillWaypoint(Vector2 previous, Vector2 current)
    {
        float overlapMinX = Mathf.Max(Mathf.Min(previous.X, current.X), SkillWaypointX - SkillWaypointHalfWidth);
        float overlapMaxX = Mathf.Min(Mathf.Max(previous.X, current.X), SkillWaypointX + SkillWaypointHalfWidth);
        bool vertical = Mathf.IsEqualApprox(previous.X, current.X);
        if (vertical ? previous.X < SkillWaypointX - SkillWaypointHalfWidth ||
                       previous.X > SkillWaypointX + SkillWaypointHalfWidth : overlapMinX > overlapMaxX)
            return false;

        float firstY = vertical ? previous.Y : Mathf.Lerp(previous.Y, current.Y,
            (overlapMinX - previous.X) / (current.X - previous.X));
        float lastY = vertical ? current.Y : Mathf.Lerp(previous.Y, current.Y,
            (overlapMaxX - previous.X) / (current.X - previous.X));
        return Mathf.Min(firstY, lastY) <= FloorY && Mathf.Max(firstY, lastY) >= FloorY - SkillWaypointHeight;
    }

    public override void _Draw()
    {
        if (Kind != TutorialKind.Skill)
            return;

        Color accent = _skillWaypointPassed ? RuinGeometryPalette.GateUnlocked : RuinGeometryPalette.GateActive;
        for (float x = SkillWaypointX - 168f; x < SkillWaypointX - 36f; x += 32f)
        {
            Vector2 tip = new(x + 10f, FloorY - 7f);
            DrawPolyline(new[] { tip + new Vector2(-14f, -6f), tip, tip + new Vector2(-14f, 6f) }, accent, 3f, true);
        }

        Vector2 mark = new(SkillWaypointX, FloorY - 28f);
        DrawArc(mark, 20f, 0f, Mathf.Tau, 32, accent, 2f, true);
        GeometricDraw.Diamond(this, mark, 8f, 11f, accent);
    }

    internal void OnAttackStarted(PlayerAttackCue cue)
    {
        if (cue.IsSkill)
            _skillUses++;
    }

    private void OnAttackLanded(PlayerHitCue cue)
    {
        if (Kind == TutorialKind.Attack && !cue.IsSkill)
            _attackHits++;
    }

    private void OnActiveDeviceChanged(InputDeviceKind _)
    {
        if (!_completed && _hud is not null && GodotObject.IsInstanceValid(_hud))
            _hud.ArenaMessage = _player.IsDown ? StageRuntimeWiring.FormatDefeatMessage() : GoalText();
    }

    private void OnTelegraphStarted(EnemyTelegraphCue cue)
    {
        _trackingAreaStrike = cue.Attack.Kind == BossAttackKind.DelayedArea;
        _areaStrikeHit = false;
    }

    private void OnDefenseResolved(PlayerDefenseCue cue)
    {
        if (Kind == TutorialKind.TimeSlow && _timeSlow.Active && cue.DeliveryKind == AttackDeliveryKind.Projectile &&
            cue.Result is DefenseResult.Blocked or DefenseResult.PerfectBlocked or DefenseResult.Dodged or DefenseResult.PerfectDodged)
            _timeSlowUsed = true;
        if (_trackingAreaStrike && cue.AttackKind == BossAttackKind.DelayedArea && cue.Result == DefenseResult.Hit)
            _areaStrikeHit = true;
        if ((Kind == TutorialKind.Defense || Kind == TutorialKind.PerfectDefense) &&
            cue.Result == DefenseResult.PerfectBlocked)
        {
            _perfectBlock = true;
        }
        if ((Kind == TutorialKind.Dodge || Kind == TutorialKind.PerfectDefense) &&
            cue.Result == DefenseResult.PerfectDodged)
        {
            _perfectDodge = true;
        }
    }

    private bool IsComplete() => Kind switch
    {
        TutorialKind.Movement => _moved && _jumpSeen,
        TutorialKind.Attack => _attackHits >= 3,
        TutorialKind.Skill => _skillUses >= 3 && _skillWaypointPassed,
        TutorialKind.Defense => _blockCount >= 3,
        TutorialKind.Dodge => _dodgeCount >= 3,
        TutorialKind.PerfectDefense => _perfectBlock && _perfectDodge,
        TutorialKind.TimeSlow => _timeSlowUsed,
        TutorialKind.Combat => _combatCleared,
        TutorialKind.DelayedArea => _areaEvasions >= 2,
        _ => false
    };

    private string GoalText() => Kind switch
    {
        TutorialKind.Movement => "移动左右，然后完成一次跳跃",
        TutorialKind.Attack => "对训练目标完成 3 次普通攻击命中",
        TutorialKind.Skill => "释放 3 次技能，再用技能位移通过路线",
        TutorialKind.Defense => "完成 3 次格挡",
        TutorialKind.Dodge => "完成 3 次闪避",
        TutorialKind.PerfectDefense => "捕捉前摇信号完成完美格挡与完美闪避（金色可格挡，猩红须闪避）",
        TutorialKind.TimeSlow => ActInput.ActiveDevice == InputDeviceKind.Gamepad
            ? "按住 LB 展开时缓，规避、格挡或观察来袭弹道 0.4 秒"
            : "按住 Q 展开时缓，规避、格挡或观察来袭弹道 0.4 秒",
        TutorialKind.DelayedArea => "紫光范围不可格挡，在紫环收缩前撤出或闪避 2 次",
        _ => "击败场景内的训练敌人"
    };

    internal static KeyPromptItem[] KeyPromptsFor(TutorialKind kind) => kind switch
    {
        TutorialKind.Movement =>
        [
            new("A / D", "左右移动", RuinGeometryPalette.PlatformTopLit, "左摇杆"),
            new("Space", "跳跃", RuinGeometryPalette.PlatformTopLit, "A")
        ],
        TutorialKind.Attack =>
        [
            new("J / 左键", "普通攻击", RuinGeometryPalette.PlayerBlade, "X"),
            new("A / D", "移动靠近", RuinGeometryPalette.PlatformTopLit, "左摇杆")
        ],
        TutorialKind.Skill =>
        [
            new("WASD + K", "方向位移技能", RuinGeometryPalette.PlayerShieldEdge, "左摇杆 + Y"),
            new("K", "释放技能", RuinGeometryPalette.PlayerBlade, "Y")
        ],
        TutorialKind.Defense =>
        [
            new("按住 Ctrl", "格挡金光攻击", RuinGeometryPalette.TelegraphNormal, "按住 RB"),
            new("A / D", "靠近靶标", RuinGeometryPalette.PlatformTopLit, "左摇杆")
        ],
        TutorialKind.Dodge =>
        [
            new("Shift", "闪避猩红攻击", RuinGeometryPalette.TelegraphBreakGrab, "B"),
            new("A / D", "靠近靶标", RuinGeometryPalette.PlatformTopLit, "左摇杆")
        ],
        TutorialKind.PerfectDefense =>
        [
            new("瞬间 Ctrl", "金光 · 完美格挡", RuinGeometryPalette.TelegraphNormal, "瞬间 RB"),
            new("瞬间 Shift", "猩红 · 完美闪避", RuinGeometryPalette.TelegraphBreakGrab, "瞬间 B")
        ],
        TutorialKind.DelayedArea =>
        [
            new("A / D", "撤出紫环范围", RuinGeometryPalette.TelegraphDelayedArea, "左摇杆"),
            new("Shift", "闪避紫光引爆", RuinGeometryPalette.DodgeTeal, "B"),
            new("WASD + K", "技能脱离", RuinGeometryPalette.PlayerShieldEdge, "左摇杆 + Y")
        ],
        TutorialKind.TimeSlow =>
        [
            new("按住 Q", "展开时缓", RuinGeometryPalette.HudTime, "按住 LB")
        ],
        _ =>
        [
            new("J / 左键", "攻击", RuinGeometryPalette.PlayerBlade, "X"),
            new("WASD + K", "技能", RuinGeometryPalette.PlayerShieldEdge, "左摇杆 + Y"),
            new("Ctrl", "格挡(金)", RuinGeometryPalette.TelegraphNormal, "RB"),
            new("Shift", "闪避(红/紫)", RuinGeometryPalette.DodgeTeal, "B"),
            new("Q", "时缓", RuinGeometryPalette.HudTime, "LB")
        ]
    };

    private void Complete()
    {
        _completed = true;
        if (GetNodeOrNull<RunSession>("/root/RunSession") is { } session)
            session.Clear();
        _hud.IsObjectiveCleared = true;
        _hud.ArenaMessage = "目标完成，正在进入下一场景";
        StageRuntimeWiring.ScheduleSceneChange(this, NextScene);
    }
}
