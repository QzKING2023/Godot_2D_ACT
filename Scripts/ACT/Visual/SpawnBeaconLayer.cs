using System;
using System.Collections.Generic;
using ACTSpike.ACT.Arena;
using Godot;

namespace ACTSpike.ACT.Visual;

public partial class SpawnBeaconLayer : Node2D
{
    public LockGateEncounterController Encounter { get; init; } = null!;
    private IReadOnlyList<EncounterSpawnSpec> _spawns = Array.Empty<EncounterSpawnSpec>();

    public override void _Ready()
    {
        ZIndex = 4;
        Encounter.SpawnTelegraphStarted += OnTelegraph;
        SetProcess(false);
    }

    public override void _ExitTree() => Encounter.SpawnTelegraphStarted -= OnTelegraph;

    private void OnTelegraph(EncounterSpawnTelegraphCue cue)
    {
        _spawns = cue.Spawns;
        SetProcess(true);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        if (!Encounter.IsWaitingForNextWave)
            SetProcess(false);
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (!Encounter.IsWaitingForNextWave)
            return;

        float progress = Encounter.NextWaveSpawnProgress;
        Color accent = RuinGeometryPalette.TelegraphNormal;
        foreach (var spawn in _spawns)
        {
            float surface = spawn.Position.Y < FormalStage.HighPlatformTopY
                ? FormalStage.HighPlatformTopY : FormalStage.FloorY;
            Vector2 foot = new(spawn.Position.X, surface - 3f);
            float width = Mathf.Lerp(43f, 12f, progress);
            float height = Mathf.Lerp(25f, 98f, progress);
            GeometricDraw.Diamond(this, foot, width, width * 0.26f, accent with { A = 0.6f });
            DrawLine(foot, foot - new Vector2(0f, height), accent with { A = 0.7f }, 2f, true);
            GeometricDraw.Diamond(this, foot - new Vector2(0f, height), 6f, 10f, accent);
        }
    }
}
