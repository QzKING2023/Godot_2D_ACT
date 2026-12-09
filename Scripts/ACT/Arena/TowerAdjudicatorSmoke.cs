using System;
using System.Linq;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Player;
using Godot;

namespace ACTSpike.ACT.Arena;

public static class TowerAdjudicatorSmoke
{
    [SmokeProbe(93)]
    public static void Check(Node host, Action<string> fail)
    {
        var stage = new SubViewport { World2D = new World2D() };
        var windows = new CombatWindowConfig { BossSpawnSeconds = 0f, EnemyInitialDelaySeconds = 0f };
        var playerStart = new Vector2(220f, 17f);
        var player = new PlayerController { Position = playerStart, Windows = windows, DodgeSpeed = 0f };
        var boss = new TowerProbeBoss { Position = new Vector2(100f, -10f), Gravity = 0f };
        var roster = new StageEnemyRoster();
        var timeSlow = new TimeSlowManager();
        var floor = new StaticBody2D
        {
            Position = new Vector2(400f, 60f),
            CollisionLayer = CombatCollisionMasks.WorldGeometry,
            CollisionMask = CombatCollisionMasks.None
        };
        floor.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(1000f, 40f) } });
        stage.AddChild(floor);
        stage.AddChild(player);
        stage.AddChild(boss);
        stage.AddChild(roster);
        stage.AddChild(timeSlow);
        host.AddChild(stage);

        bool failed = false;
        try
        {
            boss.Bind(player, windows);
            roster.BindTimeSlow(timeSlow);
            roster.Register(boss);
            int bladeCounters = 0;
            roster.EnemyBladeCounterDeflected += _ => bladeCounters++;
            boss.Step(0);
            Expect(boss.IsBoss && boss.Hp == 50f && boss.Posture == 100f, "boss identity and resources");
            boss.Step(1);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.TelegraphSeconds == 0.56f,
                "first gold slash windup");
            Parry(561);
            Expect(boss.State == EnemyState.Strike && boss.Posture == 70f, "first gold parry keeps the attack active");
            boss.Step(771);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.TelegraphSeconds == 0.44f,
                "second gold slash follows the first");
            Parry(1211);
            Expect(boss.State == EnemyState.Strike && boss.Posture == 40f, "second gold parry keeps the attack active");
            boss.Step(1421);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.Kind == BossAttackKind.BreakGrab &&
                boss.CurrentAttack.TelegraphSeconds == 0.72f, "third beat is an unblockable thrust");
            float refund = 0f;
            player.TimeResourceRefund += amount => refund += amount;
            player.ResetTo(playerStart);
            SetAction("dodge", true);
            player._Process(0);
            player._PhysicsProcess(0.05);
            boss.Step(2151);
            boss.Step(2151);
            SetAction("dodge", false);
            Expect(player.Hp == player.MaxHp && refund == 20f, "perfect dodge of the thrust refunds 20 time");
            boss.Step(2361);
            boss.Step(3011);
            boss.Step(3200);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.TelegraphSeconds == 0.88f,
                "charged cleave after the combo at close range");
            Parry(4090);
            Expect(boss.Posture == 0f && boss.IsPostureBroken, "charged cleave parry can break posture");

            boss.ResetTo(new Vector2(100f, -10f));
            boss.Step(4090);
            var slash = new EnemyHitContext(1f, playerStart, Vector2.Left);
            Expect(boss.TakeHit(slash) == EnemyHitOutcome.Damaged && boss.Posture == 94f && boss.State == EnemyState.Idle,
                "frontal slash reduces posture without interrupting neutral behavior");
            Expect(boss.TakeHit(slash with { Damage = 2f, IsDirectionalSkill = true }) == EnemyHitOutcome.Damaged &&
                boss.Posture == 78f, "frontal directional skill reduces posture by 16");
            Expect(boss.TakeHit(slash) == EnemyHitOutcome.Deflected && boss.Hp == 47f && boss.Posture == 78f &&
                bladeCounters == 1 && boss.State == EnemyState.Telegraph && boss.CurrentAttack.TelegraphSeconds == 0.45f,
                "third frontal hit is deflected and immediately starts the counter");
            Parry(4550);
            Expect(boss.Posture == 48f, "blade counter can be perfect-blocked for 30 posture");

            boss.ResetTo(new Vector2(100f, -10f));
            boss.Step(4550);
            boss.TakeHit(slash);
            boss.TakeHit(slash);
            var crossingSkill = slash with { Damage = 2f, IsDirectionalSkill = true, CrossedTargetCenterline = true };
            Expect(boss.TakeHit(crossingSkill) == EnemyHitOutcome.Damaged && boss.Posture == 72f &&
                boss.TakeHit(slash) == EnemyHitOutcome.Damaged && boss.Hp == 45f && boss.State == EnemyState.Idle,
                "crossing behind bypasses the counter and resets the frontal count");

            PrepareCleave(5000);
            Parry(9100);
            Expect(boss.Posture == 55f && boss.State == EnemyState.Hitstun, "cleave parry removes 45 posture and staggers");
            boss.Step(9990);
            Expect(boss.State == EnemyState.Hitstun, "cleave stagger lasts at least 0.89s");
            boss.Step(10010);
            Expect(boss.State != EnemyState.Hitstun, "cleave stagger ends at 0.90s");

            PrepareCleave(11000);
            windows.PerfectGuardSeconds = -0.01f;
            Parry(15100);
            Expect(player.MaxGuard - player.Guard > windows.GuardDamagePerBlockedHit && boss.Posture == 100f,
                "ordinary cleave block consumes extra guard");
            windows.PerfectGuardSeconds = 0.25f;

            player.ResetTo(new Vector2(600f, 17f));
            boss.ArenaMinX = 100f;
            boss.ResetTo(new Vector2(100f, -10f));
            boss.Step(16000);
            boss.Step(16020);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.TelegraphSeconds == 0.50f,
                "ranged opponent triggers the aimed blade volley");
            boss.Step(16120);
            Expect(boss.GlobalPosition.X == 100f, "backward retreat respects the arena edge");
            boss.Step(16530);
            boss.Step(16530);
            var firstBlade = stage.GetChildren().OfType<EnemyProjectile>().SingleOrDefault(blade => !blade.IsConsumed);
            Expect(firstBlade is not null, "the first release spawns one physical blade");
            if (firstBlade is not null)
            {
                float normalDistance = StepBlade(firstBlade, 0.05f);
                SetAction("time_slow", true);
                timeSlow._Process(0);
                float slowDistance = StepBlade(firstBlade, 0.05f * (float)Engine.TimeScale);
                Expect(timeSlow.Active && Mathf.IsEqualApprox(slowDistance, normalDistance * 0.35f),
                    "time slow reduces physical blade travel");
                SetAction("time_slow", false);
                timeSlow.Reset();
                Reflect(firstBlade);
                Expect(boss.Hp == 48f && boss.Posture == 72f, "returned blade deals 2 HP and 28 posture damage");
            }
            boss.Step(16770);
            Expect(EnemyProjectile.CountActiveIn(stage) == 0, "second blade waits for the staggered release");
            boss.Step(16800);
            var secondBlade = stage.GetChildren().OfType<EnemyProjectile>().SingleOrDefault(blade => !blade.IsConsumed);
            Expect(secondBlade is not null, "volley releases a second blade");
            if (secondBlade is not null)
                Reflect(secondBlade);
            Expect(boss.Hp == 46f && boss.Posture == 44f, "both staggered blades can be returned");

            player.ResetTo(playerStart);
            boss.ResetTo(new Vector2(100f, -10f));
            boss.Step(17000);
            var returnedBlade = slash with { Damage = 2f, IsReflectedProjectile = true, BypassFrontalDefense = true };
            boss.TakeHit(returnedBlade);
            boss.TakeHit(returnedBlade);
            boss.TakeHit(returnedBlade);
            boss.Step(17020);
            Parry(17600);
            boss.Step(17850);
            Expect(boss.IsPostureBroken && boss.Posture == 0f, "depleting posture cuts the combo short");

            windows.EnemyInitialDelaySeconds = 3f;
            boss.ResetTo(new Vector2(100f, -10f));
            boss.Step(18000);
            boss.TakeHit(slash);
            boss.TakeHit(slash);
            boss.Step(19610);
            Expect(boss.TakeHit(slash) == EnemyHitOutcome.Damaged && bladeCounters == 1,
                "three frontal hits outside the 1.60s window do not trigger a counter");
            if (!failed)
                GD.Print("[Smoke] PASS tower adjudicator phase one (combo, cleave, reflected blades, blade counter)");
        }
        finally
        {
            SetAction("block", false);
            SetAction("dodge", false);
            SetAction("time_slow", false);
            host.RemoveChild(stage);
            stage.Free();
        }

        void Parry(ulong msec)
        {
            player.ResetTo(playerStart);
            player._PhysicsProcess(0.05);
            SetAction("block", true);
            player._PhysicsProcess(0);
            boss.Step(msec);
            boss.Step(msec);
            SetAction("block", false);
        }

        void PrepareCleave(ulong start)
        {
            boss.ResetTo(new Vector2(100f, -10f));
            player.ResetTo(playerStart);
            boss.Step(start);
            boss.Step(start + 1);
            boss.Step(start + 570);
            boss.Step(start + 780);
            boss.Step(start + 1230);
            boss.Step(start + 1440);
            boss.Step(start + 2170);
            boss.Step(start + 2380);
            boss.Step(start + 3030);
            boss.Step(start + 3200);
        }

        static float StepBlade(EnemyProjectile blade, float seconds)
        {
            Vector2 from = blade.GlobalPosition;
            blade._PhysicsProcess(seconds);
            return from.DistanceTo(blade.GlobalPosition);
        }

        void Reflect(EnemyProjectile blade)
        {
            player.ResetTo(new Vector2(600f, 17f));
            player._PhysicsProcess(0.05);
            SetAction("block", true);
            player._PhysicsProcess(0);
            for (int i = 0; i < 70 && blade.Faction == ProjectileFaction.Enemy && !blade.IsConsumed; i++)
                blade._PhysicsProcess(0.02f);
            SetAction("block", false);
            Expect(blade.Faction == ProjectileFaction.PlayerReflected, "perfect guard turns the blade friendly");
            for (int i = 0; i < 40 && !blade.IsConsumed; i++)
                blade._PhysicsProcess(0.02f);
        }

        void Expect(bool condition, string contract)
        {
            if (condition) return;
            failed = true;
            fail($"tower-adjudicator: {contract}");
        }
    }

    private static void SetAction(string action, bool pressed)
    {
        using var inputEvent = new InputEventAction { Action = action, Pressed = pressed };
        Godot.Input.ParseInputEvent(inputEvent);
        Godot.Input.FlushBufferedEvents();
    }
}

internal partial class TowerProbeBoss : TowerAdjudicatorBoss
{
    private ulong _ticks;

    protected override ulong NowMsec => _ticks;

    public void Step(ulong msec)
    {
        _ticks = msec;
        _PhysicsProcess(0);
    }
}
