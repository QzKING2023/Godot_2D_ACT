using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class BossMoveSetConfig : Resource
{
    [Export] public BossPostureConfig Posture { get; set; } = new();
    [Export] public BossMoveConfig? FirstSlash { get; set; }
    [Export] public BossMoveConfig? SecondSlash { get; set; }
    [Export] public BossMoveConfig? CrimsonThrust { get; set; }
    [Export] public BossMoveConfig? ChargedCleave { get; set; }
    [Export] public BossMoveConfig? BladeVolley { get; set; }
    [Export] public BossMoveConfig? BladeCounter { get; set; }
    [Export] public BossMoveConfig? CrimsonCounter { get; set; }
    [Export] public BossMoveConfig? GroundShockwave { get; set; }
    [Export] public BossMoveConfig? RingArray { get; set; }
    [Export] public float AntiTurtleBlockSeconds { get; set; } = 1.1f;
    [Export] public float PhaseTwoRecoveryMultiplier { get; set; } = 0.8f;
    [Export] public float PhaseTwoVolleyActiveSeconds { get; set; } = 0.62f;
    [Export] public float PhaseTwoThresholdHp { get; set; } = 25f;
    [Export] public float BossHp { get; set; } = 50f;
}
