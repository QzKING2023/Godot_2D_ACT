using ACTSpike.ACT.Enemy;
using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class BossMoveConfig : Resource
{
    [Export] public float Damage { get; set; }
    [Export] public float TelegraphSeconds { get; set; }
    [Export] public float ActiveSeconds { get; set; }
    [Export] public float RecoverySeconds { get; set; }
    [Export] public float Range { get; set; }
    [Export] public float HazardRadius { get; set; }
    [Export] public float GuardDamageMultiplier { get; set; } = 1f;

    public BossAttackDefinition Apply(BossAttackDefinition definition) => definition with
    {
        Damage = Damage,
        TelegraphSeconds = TelegraphSeconds,
        ActiveSeconds = ActiveSeconds,
        RecoverySeconds = RecoverySeconds,
        Range = Range,
        HazardRadius = HazardRadius,
        GuardDamageMultiplier = GuardDamageMultiplier
    };
}
