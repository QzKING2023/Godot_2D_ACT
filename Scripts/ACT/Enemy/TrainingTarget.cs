using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Enemy;

/// <summary>
/// Dedicated tutorial training pillar (演练靶标), decoupled from boss identity and combat AI.
/// Holds its ground as a symmetric geometric pillar with fixed or alternating attack drills.
/// </summary>
public partial class TrainingTarget : EnemyController
{
    public const string DefaultDisplayName = "演练靶标";

    public BossAttackKind? FixedAttackKind { get; init; }
    public bool IncludeDelayedAreaInCycle { get; init; }

    private int _attackCycle;

    public TrainingTarget()
    {
        Name = "TrainingTarget";
        DisplayName = DefaultDisplayName;
        IsBoss = false;
        ChaseSpeed = 0f;
    }

    public override bool UsesEncounterAttackToken => false;

    protected override EnemyVisual CreateVisual()
        => new TrainingTargetVisual { Name = "Visual" };

    protected override BossAttackDefinition SelectNextAttack()
    {
        BossAttackKind kind = FixedAttackKind ?? NextCycleKind();
        return kind switch
        {
            BossAttackKind.BreakGrab => BossAttackDefinition.CreateBreakGrab(Windows),
            BossAttackKind.DelayedArea => BossAttackDefinition.CreateDelayedArea(Windows),
            _ => BossAttackDefinition.CreateNormal(Windows)
        };
    }

    private BossAttackKind NextCycleKind()
    {
        BossAttackKind kind = _attackCycle switch
        {
            1 => BossAttackKind.BreakGrab,
            2 => BossAttackKind.DelayedArea,
            _ => BossAttackKind.Normal
        };
        _attackCycle = (_attackCycle + 1) % (IncludeDelayedAreaInCycle ? 3 : 2);
        return kind;
    }

    protected override void OnReset()
    {
        _attackCycle = 0;
    }

    protected override void ThinkIdleOrChase()
    {
        Velocity = Velocity with { X = 0f };
        PlayerController? player = TargetPlayer;
        if (player is null || !GodotObject.IsInstanceValid(player))
        {
            SetState(EnemyState.Idle, "training pillar idle");
            return;
        }

        float engageRange = Mathf.Max(Windows.EnemyAttackRange, 195f);
        float distance = player.GlobalPosition.DistanceTo(GlobalPosition);
        bool inRange = distance <= engageRange &&
                       Mathf.Abs(player.GlobalPosition.Y - GlobalPosition.Y) < 110f;

        if (inRange && CanStartAttack && TryBeginTelegraph())
            return;

        SetState(EnemyState.Idle, "training pillar holding");
    }
}
