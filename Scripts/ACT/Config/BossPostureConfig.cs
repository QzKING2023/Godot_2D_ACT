using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class BossPostureConfig : Resource
{
    [Export] public float MaxPosture { get; set; } = 100f;
    [Export] public float RechargeDelaySeconds { get; set; } = 4f;
    [Export] public float RechargePerSecond { get; set; } = 12f;
    [Export] public float BreakDurationSeconds { get; set; } = 2.2f;
    [Export] public float FrontalSlashLoss { get; set; } = 6f;
    [Export] public float DirectionalSkillLoss { get; set; } = 16f;
    [Export] public float PerfectBlockLoss { get; set; } = 30f;
    [Export] public float CleavePerfectBlockLoss { get; set; } = 45f;
    [Export] public float ReflectedProjectileLoss { get; set; } = 28f;
}
