using System;
using System.Linq;
using ACTSpike.ACT.Audio;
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
            var audio = CombatAudioController.AttachRoster(stage, player, roster, timeSlow);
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
            Expect(audio.IsSilentMode && audio.LastCue == CombatSfxId.TowerBladeClash,
                "blade counter emits the dedicated clash in silent smoke");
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
            for (int i = 0; i < 4; i++)
                boss.TakeHit(returnedBlade);
            Expect(boss.IsPostureBroken && audio.LastCue == CombatSfxId.TowerPostureShatter,
                "posture collapse emits the dedicated shatter");

            windows.EnemyInitialDelaySeconds = 0f;
            boss.ArenaMaxX = 900f;
            boss.ArenaGroundY = 40f;
            boss.ArenaGroundMinX = 60f;
            boss.ArenaGroundMaxX = 920f;
            boss.ResetTo(new Vector2(100f, -10f));
            player.ResetTo(playerStart);
            boss.Step(20000);
            int overloads = 0;
            roster.EnemyOverloadPulseTriggered += cue =>
            {
                if (cue.Cue.PhaseNumber == 2 && boss.IsInvulnerable && boss.Posture == 100f)
                    overloads++;
            };
            boss.TakeHit(crossingSkill with { Damage = 25f });
            Expect(boss.Hp == 25f && boss.Posture == 100f && boss.IsInvulnerable && overloads == 1,
                "half health immediately reforges posture and publishes the invulnerable overload");
            boss.Step(20749);
            Expect(boss.TakeDamage(10f) == false && boss.Hp == 25f && player.Hp == player.MaxHp,
                "overload rejects all incoming damage and deals no damage to the player");
            player._PhysicsProcess(0);
            Expect(player.Velocity.X > 0f, "overload pushes the nearby player horizontally away");
            SetPlayerPosition(new Vector2(600f, playerStart.Y));
            boss.Step(20750);
            Expect(!boss.IsInvulnerable && overloads == 1, "overload ends after exactly 0.75 seconds");
            boss.Step(20751);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.Name == "裂地震波" &&
                boss.CurrentAttack.TelegraphSeconds == 0.76f && boss.GlobalPosition.X == 100f,
                "phase two opens with a readable ground shockwave windup");
            boss.Step(21505);
            Expect(ActiveHazards<TowerShockwave>().Length == 0, "ground shockwave waits for its windup");
            boss.Step(21520);
            var wave = ActiveHazards<TowerShockwave>().SingleOrDefault();
            Expect(wave is not null, "ground shockwave spawns at the end of its windup");
            Expect(audio.LastCue == CombatSfxId.TowerShockwave, "shockwave activation emits its low-frequency cue");
            if (wave is not null)
            {
                float startX = wave.GlobalPosition.X;
                Rect2 launchedFootprint = wave.Footprint;
                launchedFootprint.Position += wave.GlobalPosition;
                Expect(startX == 79f && launchedFootprint.Position == boss.GroundShockwaveWarning.Position,
                    "shockwave starts flush with the indicated ground edge while the boss remains inset");
                wave._PhysicsProcess(0.10);
                float normalDistance = wave.GlobalPosition.X - startX;
                SetAction("time_slow", true);
                timeSlow._Process(0);
                startX = wave.GlobalPosition.X;
                wave._PhysicsProcess(0.10 * Engine.TimeScale);
                Expect(timeSlow.Active && Mathf.IsEqualApprox(normalDistance, 72f) &&
                    Mathf.IsEqualApprox(wave.GlobalPosition.X - startX, 25.2f),
                    "ground shockwave travels at 720 px/s and slows to 35%");
                SetAction("time_slow", false);
                timeSlow.Reset();

                SetPlayerPosition(new Vector2(310f, playerStart.Y - 96f));
                wave._PhysicsProcess(0.20);
                Expect(player.Hp == player.MaxHp, "96px platforms keep the player above the shockwave");
                SetPlayerPosition(new Vector2(470f, playerStart.Y - 62f));
                wave._PhysicsProcess(0.20);
                Expect(player.Hp == player.MaxHp, "jump clearance keeps the player above the shockwave");
                SetPlayerPosition(new Vector2(610f, playerStart.Y));
                SetAction("block", true);
                player._PhysicsProcess(0);
                wave._PhysicsProcess(0.20);
                SetAction("block", false);
                Expect(player.Hp == player.MaxHp - 24f, "ground shockwave deals 24 damage through guard");
                wave._PhysicsProcess(1.0);
                Expect(wave.GlobalPosition.X + wave.Footprint.End.X == boss.GroundShockwaveWarning.End.X,
                    "advancing shockwave reaches the opposite edge of the warning");
            }

            SetPlayerPosition(new Vector2(600f, playerStart.Y - 96f));
            boss.Step(21869);
            Expect(EnemyProjectile.CountActiveIn(stage) == 0, "air snipe waits 0.35s after the shockwave");
            boss.Step(21870);
            var sniperBlades = ActiveBlades();
            Expect(sniperBlades.Length == 2 && sniperBlades.All(blade => blade.Speed > EnemyProjectile.DefaultEnemySpeed) &&
                sniperBlades.All(blade => blade.Direction.Y < 0f) &&
                sniperBlades.Any(blade => blade.Direction.IsEqualApprox(blade.GlobalPosition.DirectionTo(player.GlobalPosition))),
                "two faster blades pursue the player's new airborne position, with one directly on target");
            boss.Step(22000);
            boss.Step(22410);

            SetPlayerPosition(playerStart);
            boss.Step(22560);
            boss.Step(23110);
            var rings = ActiveHazards<TowerJudgmentRing>().OrderBy(ring => ring.GlobalPosition.X).ToArray();
            var barrage = ActiveBlades().Except(sniperBlades).ToArray();
            Expect(rings.Length == 3 && rings.All(ring => ring.Radius == 135f && ring.GlobalPosition.Y == 40f) &&
                rings.Select(ring => ring.GlobalPosition.X).Distinct().Count() == 3 && barrage.Length == 5,
                "three grounded rings and a physical fan volley activate together");
            boss.Step(23300);
            Expect(boss.State == EnemyState.Telegraph && boss.CurrentAttack.Name.Contains("突进金斩") &&
                ActiveHazards<TowerJudgmentRing>().Length == 3,
                "the lunge chain starts while all rings are still armed");

            // Bring posture into reach of one real reflected blade, leaving every ring armed.
            boss.TakeHit(returnedBlade);
            boss.TakeHit(returnedBlade);
            boss.TakeHit(returnedBlade);
            if (barrage.Length == 5)
            {
                SetAction("time_slow", true);
                timeSlow._Process(0);
                Expect(timeSlow.Active, "time slow engages before the ring volley reflection");
                Reflect(barrage[2], playerStart, 0.02f * (float)Engine.TimeScale, 220);
                SetAction("time_slow", false);
                timeSlow.Reset();
            }
            Expect(boss.IsPostureBroken && ActiveHazards<TowerGroundHazard>().Length == 0 &&
                EnemyProjectile.CountActiveIn(stage) == 0, "reflection breaks posture and clears every live hazard immediately");

            ulong ringsArmedAt = StartRingArray(30000);
            SetAction("time_slow", true);
            timeSlow._Process(0);
            Expect(timeSlow.Active, "time slow engages during the ring fuse");
            CheckRings(ringsArmedAt + 1499, 3);
            CheckRings(ringsArmedAt + 1500, 2);
            Expect(player.Hp < player.MaxHp, "the closest ring detonates into the player");
            CheckRings(ringsArmedAt + 1849, 2);
            CheckRings(ringsArmedAt + 1850, 1);
            CheckRings(ringsArmedAt + 2199, 1);
            CheckRings(ringsArmedAt + 2200, 0);
            SetAction("time_slow", false);
            timeSlow.Reset();

            CheckLateVolley(40000);
            CheckCounterVariants(50000);

            StartRingArray(60000);
            boss.ResetTo(new Vector2(100f, -10f));
            Expect(ActiveHazards<TowerGroundHazard>().Length == 0 && EnemyProjectile.CountActiveIn(stage) == 0,
                "round reset cancels rings, blades and the still-travelling wave");

            StartRingArray(70000);
            boss.TakeDamage(100f);
            Expect(boss.IsDefeated && ActiveHazards<TowerGroundHazard>().Length == 0 &&
                EnemyProjectile.CountActiveIn(stage) == 0, "defeat cancels all outstanding hazards");

            StartRingArray(80000);
            stage.RemoveChild(boss);
            Expect(ActiveHazards<TowerGroundHazard>().Length == 0 && EnemyProjectile.CountActiveIn(stage) == 0,
                "retiring the boss from the tree cancels all outstanding hazards");
            boss.Free();
            if (!failed)
                GD.Print("[Smoke] PASS tower adjudicator (phase one, overload, shockwave, air snipe, ring array, reflected break)");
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

        THazard[] ActiveHazards<THazard>() where THazard : TowerGroundHazard =>
            stage.GetChildren().OfType<THazard>().Where(hazard => hazard.IsActive).ToArray();

        EnemyProjectile[] ActiveBlades() =>
            stage.GetChildren().OfType<EnemyProjectile>().Where(blade => !blade.IsConsumed).ToArray();

        ulong StartRingArray(ulong start)
        {
            boss.ResetTo(new Vector2(100f, -10f));
            SetPlayerPosition(new Vector2(600f, playerStart.Y));
            boss.Step(start);
            boss.TakeDamage(25f);
            boss.Step(start + 751);
            boss.Step(start + 1520);
            boss.Step(start + 1870);
            boss.Step(start + 2000);
            boss.Step(start + 2410);
            SetPlayerPosition(playerStart);
            boss.Step(start + 2560);
            boss.Step(start + 3110);
            Expect(ActiveHazards<TowerJudgmentRing>().Length == 3 && ActiveHazards<TowerShockwave>().Length == 1 &&
                EnemyProjectile.CountActiveIn(stage) > 0, "a fresh ring array overlaps the travelling wave and blades");
            return start + 3110;
        }

        void CheckRings(ulong at, int count)
        {
            boss.Step(at);
            foreach (var ring in ActiveHazards<TowerJudgmentRing>())
                ring._PhysicsProcess(0);
            Expect(ActiveHazards<TowerJudgmentRing>().Length == count, "rings detonate at their real-time staggered deadlines");
        }

        void CheckLateVolley(ulong start)
        {
            ulong at = StartRingArray(start);
            ulong[] comboSteps = [190, 760, 980, 1430, 1640, 2370, 2580, 3100];
            foreach (ulong elapsed in comboSteps)
                boss.Step(at + elapsed);

            SetPlayerPosition(new Vector2(600f, playerStart.Y));
            int beforeVolley = EnemyProjectile.CountActiveIn(stage);
            boss.Step(at + 3220);
            Expect(boss.IsUsingBladeVolley && Mathf.IsEqualApprox(boss.CurrentAttack.RecoverySeconds, 0.36f),
                "phase two retains the readable retreat volley with shortened recovery");
            boss.Step(at + 3730);
            boss.Step(at + 3910);
            Expect(EnemyProjectile.CountActiveIn(stage) == beforeVolley + 1, "a late first strike step still fires one blade");
            boss.Step(at + 4180);
            boss.Step(at + 4360);
            Expect(boss.State == EnemyState.Strike && EnemyProjectile.CountActiveIn(stage) == beforeVolley + 2,
                "the active window waits for the third blade without shortening its spacing");
            boss.Step(at + 4450);
            Expect(boss.State == EnemyState.Recover && EnemyProjectile.CountActiveIn(stage) == beforeVolley + 3,
                "the phase-two volley fires all three blades before recovery");
        }

        void CheckCounterVariants(ulong start)
        {
            boss.ResetTo(new Vector2(100f, -10f));
            SetPlayerPosition(new Vector2(1500f, playerStart.Y));
            boss.Step(start);
            boss.TakeDamage(25f);
            boss.Step(start + 751);
            SetPlayerPosition(playerStart);
            CounterWithThreeHits();
            Expect(boss.CurrentAttack.Kind == BossAttackKind.Normal && boss.CurrentAttack.TelegraphSeconds == 0.45f,
                "phase two can answer a third frontal hit with its gold counter");
            boss.Step(start + 1210);
            boss.Step(start + 1400);
            boss.Step(start + 1790);
            CounterWithThreeHits();
            Expect(boss.CurrentAttack.Kind == BossAttackKind.BreakGrab && boss.CurrentAttack.TelegraphSeconds == 0.58f,
                "the next counter uses a readable crimson thrust");

            void CounterWithThreeHits()
            {
                var frontal = new EnemyHitContext(1f, playerStart, Vector2.Left);
                boss.TakeHit(frontal);
                boss.TakeHit(frontal);
                Expect(boss.TakeHit(frontal) == EnemyHitOutcome.Deflected, "the third frontal hit triggers a counter");
            }
        }

        void SetPlayerPosition(Vector2 position)
        {
            player.ResetTo(position);
            player.ForceUpdateTransform();
        }

        void Reflect(EnemyProjectile blade, Vector2? position = null, float delta = 0.02f, int maxFlightSteps = 70)
        {
            Vector2 origin = blade.GlobalPosition;
            Vector2 direction = blade.Direction;
            SetPlayerPosition(position ?? new Vector2(600f, 17f));
            player._PhysicsProcess(0.05);
            SetAction("block", true);
            player._PhysicsProcess(0);
            for (int i = 0; i < maxFlightSteps && blade.Faction == ProjectileFaction.Enemy && !blade.IsConsumed; i++)
                blade._PhysicsProcess(delta);
            SetAction("block", false);
            Expect(blade.Faction == ProjectileFaction.PlayerReflected,
                $"perfect guard turns the blade friendly ({origin} aiming {direction}, ended at {blade.GlobalPosition}, player at {player.GlobalPosition})");
            for (int i = 0; i < maxFlightSteps && !blade.IsConsumed; i++)
                blade._PhysicsProcess(delta);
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
