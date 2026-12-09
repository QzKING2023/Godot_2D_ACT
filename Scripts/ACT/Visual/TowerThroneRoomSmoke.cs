using System;
using ACTSpike.ACT.Arena;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Player;
using Godot;

namespace ACTSpike.ACT.Visual;

public static class TowerThroneRoomSmoke
{
    [SmokeProbe(23)]
    public static void Check(Node host, Action<string> fail)
    {
        var scene = ResourceLoader.Load<PackedScene>("res://Scenes/TowerThroneRoom.tscn");
        if (scene is null)
        {
            fail("Tower Throne Room scene is missing");
            return;
        }

        var viewport = new SubViewport { World2D = new World2D(), Size = new Vector2I(1280, 720) };
        host.AddChild(viewport);
        var stage = scene.Instantiate<Node2D>();
        viewport.AddChild(stage);
        try
        {
            var env = RuinStageSmoke.FindEnvironmentLayer(stage);
            if (env is null || env.Theme.Name != "TowerThroneRoom" || env.Theme.TowerScale != 1.42f ||
                env.Theme.PillarCount <= RuinStageTheme.BossArena.PillarCount ||
                env.Theme.PillarSpacing >= RuinStageTheme.BossArena.PillarSpacing ||
                env.Theme.SkyTop.V >= RuinStageTheme.BossArena.SkyTop.V ||
                env.Theme.SkyHorizon.S <= RuinStageTheme.BossArena.SkyHorizon.S)
            {
                fail("Tower Throne Room atmosphere must have twilight, amber and a dense, close colonnade");
                return;
            }

            var player = stage.GetNode<PlayerController>("Player");
            var roster = stage.GetNode<StageEnemyRoster>("EnemyRoster");
            var camera = viewport.GetCamera2D();
            if (camera is null || camera.Position != new Vector2(640f, 360f) || camera.GetParent() != stage ||
                camera.Zoom != Vector2.One || roster.PrimaryBoss is not null ||
                env.GetGateState("Entrance") != RuinGateState.Unlocked ||
                env.GetGateState("Exit") != RuinGateState.Locked)
            {
                fail("Tower Throne Room must start with a fixed camera, open entrance, locked exit and dormant boss");
                return;
            }

            player.MoveAndCollide(new Vector2(50f, 0f));
            stage._PhysicsProcess(0.016);
            if (roster.PrimaryBoss is not TowerAdjudicatorBoss boss ||
                env.GetGateState("Entrance") != RuinGateState.Locked ||
                player.MoveAndCollide(new Vector2(-40f, 0f)) is null ||
                Mathf.Abs(player.CombatBodyBounds.Position.X - 50f) > 0.25f)
            {
                fail("Walking in must wake the Tower Adjudicator and physically seal the entrance at x=50");
                return;
            }

            player.Position += Vector2.Up * 2f;
            player.MoveAndCollide(new Vector2(1240f, 0f));
            if (player.MoveAndCollide(new Vector2(10f, 0f)) is null ||
                Mathf.Abs(player.CombatBodyBounds.End.X - 1230f) > 0.25f ||
                boss.ArenaMinX <= 50f || boss.ArenaMaxX >= 1230f || boss.ArenaGroundY != 560f ||
                boss.GroundShockwaveWarning != new Rect2(50f, 508f, 1180f, 52f))
            {
                fail($"Tower Throne Room must have 1180px of clear fight width and inset boss travel bounds (player X={player.Position.X})");
                return;
            }

            foreach (float x in new[] { 270f, 1010f })
            {
                player.Position = new Vector2(x, 535f);
                if (player.MoveAndCollide(new Vector2(0f, -108f)) is not null ||
                    player.MoveAndCollide(new Vector2(0f, 30f)) is null ||
                    Mathf.Abs(player.CombatBodyBounds.End.Y - 464f) > 0.25f)
                {
                    fail($"Tower Throne Room high platform at x={x} must support the player 96px above the floor");
                    return;
                }
            }

            boss.Bind(player, new CombatWindowConfig { BossSpawnSeconds = 0f });
            boss._PhysicsProcess(0.016);
            Vector2 back = boss.GlobalPosition - new Vector2(boss.Facing * 48f, 0f);
            boss.TakeHit(new EnemyHitContext(boss.MaxHp + 5f, back, new Vector2(boss.Facing, 0f)));

            int exits = 0;
            stage.Connect("ExitReached", Callable.From(() => exits++));
            player.Position = new Vector2(1160f, 535f);
            player.MoveAndCollide(new Vector2(100f, 0f));
            stage._PhysicsProcess(0.016);
            stage._PhysicsProcess(0.016);
            if (env.GetGateState("Exit") != RuinGateState.Unlocked || player.Position.X < 1248f || exits != 1)
            {
                fail("Defeating the Tower Adjudicator must open the physical exit and crossing it must signal once");
                return;
            }

            GD.Print("[Smoke] PASS Tower Throne Room theme, fixed camera, physical trial gates and symmetric 96px platforms");
        }
        finally
        {
            host.RemoveChild(viewport);
            viewport.QueueFree();
        }
    }
}
