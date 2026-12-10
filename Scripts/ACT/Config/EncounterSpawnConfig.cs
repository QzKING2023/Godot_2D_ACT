using ACTSpike.ACT.Arena;
using Godot;

namespace ACTSpike.ACT.Config;

[GlobalClass]
public partial class EncounterSpawnConfig : Resource
{
    [Export] public EncounterEnemyArchetype Archetype { get; set; }
    [Export] public Vector2 Position { get; set; }
    [Export] public string NodeName { get; set; } = "";

    public EncounterSpawnSpec ToSpec() => new(Archetype, Position, NodeName);
}
