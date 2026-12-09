using System;
using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;

namespace ACTSpike.ACT.Arena;

public static class BossPostureSmoke
{
    [SmokeProbe(92)]
    public static void Check(Node host, Action<string> fail)
    {
        var stage = new SubViewport { World2D = new World2D() };
        var windows = new CombatWindowConfig
        {
            BossSpawnSeconds = 0f,
            EnemyInitialDelaySeconds = 0f,
            NormalAttackTelegraphSeconds = 0f
        };
        var player = new PlayerController { Position = new Vector2(0f, 17f), Windows = windows };
        var bossStart = new Vector2(100f, -10f);
        var boss = new PostureProbeBoss { IsBoss = true, MaxHp = 50f, Position = bossStart };
        var floor = new StaticBody2D
        {
            CollisionLayer = CombatCollisionMasks.WorldGeometry,
            CollisionMask = CombatCollisionMasks.None,
            Position = new Vector2(50f, 60f)
        };
        floor.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(400f, 40f) } });
        var roster = new StageEnemyRoster();
        var hud = new CombatHud { Player = player, EnemyRoster = roster };
        stage.AddChild(floor);
        stage.AddChild(player);
        stage.AddChild(boss);
        stage.AddChild(roster);
        stage.AddChild(hud);
        host.AddChild(stage);
        bool passed = true;
        try
        {
            boss.Bind(player, windows);
            roster.Register(boss);
            int reductions = 0;
            int breakStarts = 0;
            int breakEnds = 0;
            roster.EnemyPostureReduced += cue =>
            {
                if (ReferenceEquals(cue.Enemy, boss))
                    reductions++;
            };
            roster.EnemyPostureBreakChanged += cue =>
            {
                if (!ReferenceEquals(cue.Enemy, boss)) return;
                if (cue.Cue.IsBroken && cue.Cue.DurationSeconds == 2.20f)
                    breakStarts++;
                else if (!cue.Cue.IsBroken)
                    breakEnds++;
            };
            boss._PhysicsProcess(0);
            var slash = new EnemyHitContext(1f, player.GlobalPosition, Vector2.Right);
            boss.TakeHit(slash);
            if (boss.Posture != 94f || !Mathf.IsEqualApprox(boss.PostureRatio, 0.94f))
                Fail($"frontal slash should leave 94/100 posture, got {boss.Posture}");
            if (!hud.IsBossPostureBarVisible)
                Fail("HUD did not show posture for a living opted-in boss");
            var skill = slash with { Damage = 2f, IsDirectionalSkill = true };
            var reflected = slash with { Damage = 2f, IsReflectedProjectile = true, BypassFrontalDefense = true };
            boss.TakeHit(skill);
            boss.TakeHit(reflected);
            if (boss.Posture != 50f)
                Fail($"skill and reflected projectile should leave 50 posture, got {boss.Posture}");

            boss.AdvanceClock(3999);
            boss._PhysicsProcess(0);
            if (boss.Posture != 50f)
                Fail("recharge began before four seconds");
            boss.AdvanceClock(301);
            boss._PhysicsProcess(0);
            if (!Mathf.IsEqualApprox(boss.Posture, 53.6f))
                Fail($"recharge should add 3.6 posture after delay, got {boss.Posture - 50f:0.0}");

            boss.TakeHit(reflected);
            boss.TakeHit(reflected);
            if (!boss.IsPostureBroken || boss.Posture != 0f || boss.IncomingDamageMultiplier != 2f || breakStarts != 1 ||
                reductions != 5 ||
                !hud.CurrentEventBannerText.Contains("架势崩解", StringComparison.Ordinal))
                Fail("depletion did not trigger the break and HUD banner");

            float hpBefore = boss.Hp;
            boss.TakeHit(slash);
            boss.TakeHit(skill);
            if (boss.Hp != hpBefore - 6f || !boss.IsPostureBroken)
                Fail("slash and skill should deal 2 and 4 during the break");

            boss.AdvanceClock(2199);
            boss._PhysicsProcess(0);
            if (!boss.IsPostureBroken)
                Fail("break ended before 2.20 seconds");
            boss.AdvanceClock(1);
            var backSlash = slash with { AttackerOrigin = boss.GlobalPosition + Vector2.Right * 50f, MotionDirection = Vector2.Left };
            boss.TakeHit(backSlash, out float deadlineDamage);
            if (boss.IsPostureBroken || boss.Posture != boss.MaxPosture || boss.IncomingDamageMultiplier != 1f ||
                breakEnds != 1 || deadlineDamage != 1f)
                Fail("break did not end and reforge posture after 2.20 seconds");

            boss.ResetTo(bossStart);
            boss._PhysicsProcess(0); // Spawn -> Idle
            boss._PhysicsProcess(0); // Idle -> Telegraph
            player._PhysicsProcess(0.05);
            SetBlock(true);
            player._PhysicsProcess(0);
            boss._PhysicsProcess(0); // Telegraph -> Strike
            boss._PhysicsProcess(0); // Resolve the frontal perfect block
            SetBlock(false);
            if (boss.Posture != 70f)
                Fail($"perfect block should leave 70 posture, got {boss.Posture}");

            boss.TakeHit(reflected);
            boss.TakeHit(reflected);
            boss.TakeHit(skill);
            boss.ResetTo(bossStart);
            if (boss.Posture != 100f || boss.Hp != 50f || boss.IsPostureBroken)
                Fail("round reset did not restore boss posture and health");
            boss._PhysicsProcess(0);
            boss.TakeDamage(boss.MaxHp);
            if (hud.IsBossPostureBarVisible)
                Fail("HUD should hide the posture bar when the boss is defeated");
            roster.Unregister(boss);
            var guardian = new RuinGuardianBoss();
            stage.AddChild(guardian);
            roster.Register(guardian);
            if (!hud.IsBossHealthBarVisible || hud.IsBossPostureBarVisible)
                Fail("Ruin Guardian should show health only");

            if (passed)
                GD.Print("[Smoke] PASS boss posture (hit sources, recharge, break vulnerability, HUD, round reset)");
        }
        finally
        {
            SetBlock(false);
            host.RemoveChild(stage);
            stage.Free();
        }

        void Fail(string message)
        {
            passed = false;
            fail($"boss-posture: {message}");
        }
    }

    private static void SetBlock(bool pressed)
    {
        Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = pressed });
        Godot.Input.FlushBufferedEvents();
    }
}

internal partial class PostureProbeBoss : EnemyController
{
    private ulong _nowMsec;

    public override bool HasPosture => true;
    protected override ulong PostureNowMsec => _nowMsec;
    protected override bool ShouldEnterHitstunOnDamage() => false;

    public void AdvanceClock(ulong msec) => _nowMsec += msec;
}
