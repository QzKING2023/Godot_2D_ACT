using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class EncounterWaveConfig : Resource
{
    [Export] public Godot.Collections.Array<EncounterSpawnConfig> Spawns { get; set; } = new();
}
