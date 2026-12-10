using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Arena;

public partial class TowerThroneRoom : Node2D
{
    [Signal] public delegate void ExitReachedEventHandler();
    [Export(PropertyHint.File, "*.tscn")] public string NextScene { get; set; } = "";

    private const float FloorY = 560f;
    private const float LeftFightEdge = 50f;
    private const float RightFightEdge = 1230f;
    private const float GateWidth = 20f;
    private const float EnterX = 66f;
    private const float ExitX = 1248f;
    private const float BossEdgeInset = 70f;
    private const string EntranceGateId = "Entrance";
    private const string ExitGateId = "Exit";

    private CombatWindowConfig _windows = null!;
    private PlayerController _player = null!;
    private TimeSlowManager _timeSlow = null!;
    private StageEnemyRoster _roster = null!;
    private CombatHud _hud = null!;
    private RuinEnvironmentLayer _environment = null!;
    private StaticBody2D _entrance = null!;
    private StaticBody2D _exit = null!;
    private TowerAdjudicatorBoss? _boss;
    private bool _exitReached;
    private bool _defeatReported;

    public override void _Ready()
    {
        _environment = new RuinEnvironmentLayer { Name = "RuinEnvironment", Theme = RuinStageTheme.TowerThroneRoom };
        AddChild(_environment);
        _environment.AddFacetedStaticBody(this, new Rect2(0f, FloorY, 1280f, 160f));
        _environment.AddFacetedStaticBody(this, new Rect2(0f, -720f, 4f, 1280f), drawLitTopEdge: false);
        _environment.AddFacetedStaticBody(this, new Rect2(1276f, -720f, 4f, 1280f), drawLitTopEdge: false);
        _environment.AddFacetedStaticBody(this, new Rect2(160f, FloorY - 96f, 220f, 28f), oneWayCollision: true);
        _environment.AddFacetedStaticBody(this, new Rect2(900f, FloorY - 96f, 220f, 28f), oneWayCollision: true);
        _entrance = AddGate(EntranceGateId, LeftFightEdge - GateWidth, RuinGateState.Unlocked);
        _exit = AddGate(ExitGateId, RightFightEdge, RuinGateState.Locked);

        _windows = CombatConfigLoader.LoadWindows();
        _timeSlow = new TimeSlowManager { Name = "TimeSlowManager", Config = CombatConfigLoader.LoadTimeSlow() };
        AddChild(_timeSlow);
        _player = new PlayerController
        {
            Name = "Player",
            Position = new Vector2(25f, FloorY - 23f),
            Windows = _windows,
            TimeSlow = _timeSlow.Config
        };
        AddChild(_player);

        _roster = StageRuntimeWiring.AttachEnemyRoster(this, _timeSlow);
        var camera = new Camera2D { Position = new Vector2(640f, 360f) };
        AddChild(camera);
        _environment.Camera = camera;
        _hud = StageRuntimeWiring.MountStagePresentationAndHud(
            this, _player, _roster, _timeSlow, camera, "穿过试炼门柱，迎战高塔裁决者");
    }

    public override void _PhysicsProcess(double delta)
    {
        if (StageRuntimeWiring.HandleResetIfRequested(this, _timeSlow))
            return;

        if (_player.IsDown)
        {
            if (!_defeatReported)
            {
                _defeatReported = true;
                _hud.ArenaMessage = StageRuntimeWiring.FormatDefeatMessage();
            }
            return;
        }
        if (_exitReached)
            return;
        if (_boss is null && _player.GlobalPosition.X >= EnterX)
            WakeBoss();
        if (_boss is { IsDefeated: true } && _player.GlobalPosition.X >= ExitX)
        {
            _exitReached = true;
            EmitSignal(SignalName.ExitReached);
            if (!string.IsNullOrEmpty(NextScene))
                StageRuntimeWiring.ScheduleSceneChange(this, NextScene);
        }
    }

    public override void _ExitTree()
    {
        EnemyProjectile.ClearAll(this);
        TimeSlowManager.EnsureNormalScale();
    }

    private void WakeBoss()
    {
        StageRuntimeWiring.BeginCombatTelemetry(this);
        SetGateState(_entrance, EntranceGateId, RuinGateState.Locked);
        BossMoveSetConfig moves = CombatConfigLoader.LoadTowerMoves();
        _boss = new TowerAdjudicatorBoss
        {
            MoveSet = moves,
            MaxHp = moves.BossHp,
            Position = new Vector2(1160f, FloorY - 50f),
            ArenaMinX = LeftFightEdge + BossEdgeInset,
            ArenaMaxX = RightFightEdge - BossEdgeInset,
            ArenaGroundY = FloorY,
            ArenaGroundMinX = LeftFightEdge,
            ArenaGroundMaxX = RightFightEdge
        };
        AddChild(_boss);
        _boss.Bind(_player, _windows);
        _roster.Register(_boss);
        _boss.Damaged += OnBossDamaged;
        _hud.ArenaMessage = "高塔裁决者已苏醒";
    }

    private void OnBossDamaged(EnemyDamagedCue cue)
    {
        if (!cue.Defeated)
            return;

        StageRuntimeWiring.EndCombatTelemetry(this);
        SetGateState(_exit, ExitGateId, RuinGateState.Unlocked);
        _hud.IsObjectiveCleared = true;
        _hud.ArenaMessage = "王座出口已开启";
    }

    private StaticBody2D AddGate(string id, float leftX, RuinGateState state)
    {
        Rect2 barrier = new(leftX, -720f, GateWidth, FloorY + 720f);
        var gate = new StaticBody2D
        {
            Name = id + "Gate",
            Position = barrier.GetCenter(),
            CollisionMask = CombatCollisionMasks.None
        };
        gate.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = barrier.Size } });
        AddChild(gate);
        _environment.AddGate(id, new Vector2(barrier.GetCenter().X, FloorY), state, GateWidth);
        SetGateState(gate, id, state);
        return gate;
    }

    private void SetGateState(StaticBody2D gate, string id, RuinGateState state)
    {
        gate.CollisionLayer = state == RuinGateState.Locked ? CombatCollisionMasks.WorldGeometry : CombatCollisionMasks.None;
        _environment.SetGateState(id, state);
    }
}
