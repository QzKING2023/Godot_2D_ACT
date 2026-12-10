using ACTSpike.ACT.Arena;
using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class EncounterWavesConfig : Resource
{
    [Export] public float StandardDelaySeconds { get; set; } = LockGateEncounterController.DefaultInterWaveDelaySeconds;
    [Export] public float TowerApproachDelaySeconds { get; set; } = LockGateEncounterController.TowerApproachInterWaveDelaySeconds;
    [Export] public Godot.Collections.Array<EncounterWaveConfig> StandardWaves { get; set; } = new();
    [Export] public Godot.Collections.Array<EncounterWaveConfig> TowerApproachWaves { get; set; } = new();

    public EncounterWaveSpec[] BuildWaves(EncounterPreset preset)
    {
        var waves = preset == EncounterPreset.TowerApproach ? TowerApproachWaves : StandardWaves;
        var specs = new EncounterWaveSpec[waves.Count];
        for (int i = 0; i < specs.Length; i++)
        {
            var configuredSpawns = waves[i].Spawns;
            var spawns = new EncounterSpawnSpec[configuredSpawns.Count];
            for (int j = 0; j < spawns.Length; j++)
                spawns[j] = configuredSpawns[j].ToSpec();
            specs[i] = new EncounterWaveSpec(i + 1, $"第 {i + 1}/{specs.Length} 波", spawns);
        }
        return specs;
    }
}
