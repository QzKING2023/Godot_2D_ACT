using System;
using System.Threading.Tasks;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Arena;

/// <summary>Exercises the terminal routes through real SceneTree transitions after the CoreLoop smoke.</summary>
public static class TerminalFlowSmoke
{
    public static async Task Run(SceneTree tree)
    {
        string smokeSetting = OS.GetEnvironment("ACT_SMOKE");
        try
        {
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await CheckPlayerHandling(tree);
            // The startup redirect and guardian smoke have already run. Exercise normal menu routing.
            OS.SetEnvironment("ACT_SMOKE", "0");
            var title = await CheckRoutes(tree);
            SendKey(Key.Up);
            Require(title is { SelectedIndex: 3 } && title.OptionLabels[3] == "退出",
                "Title's fourth option must be reachable via keyboard navigation");
            GD.Print("[Smoke] PASS terminal flow (dual-boss exits, Tower Approach waves, live hazard cleanup, clean checkpoints, pause, R, title and rematch routes, quit selected)");
            SendKey(Key.Enter);
            await tree.ToSignal(tree.CreateTimer(0.25, ignoreTimeScale: true), SceneTreeTimer.SignalName.Timeout);
            throw new InvalidOperationException("selecting Title's 退出 option must quit the game");
        }
        catch (Exception ex)
        {
            GD.PrintErr($"[Smoke] FAIL terminal flow: {ex.Message}");
            tree.Quit(1);
        }
        finally
        {
            OS.SetEnvironment("ACT_SMOKE", smokeSetting);
        }
    }

    private static async Task CheckPlayerHandling(SceneTree tree)
    {
        var arena = tree.CurrentScene;
        arena.ProcessMode = Node.ProcessModeEnum.Disabled;
        var fixture = new Node2D();
        tree.Root.AddChild(fixture);
        var environment = new RuinEnvironmentLayer();
        fixture.AddChild(environment);
        environment.AddFacetedStaticBody(fixture, new Rect2(3000f, 500f, 1200f, 40f));
        environment.AddFacetedStaticBody(fixture, new Rect2(3200f, 400f, 280f, 18f), oneWayCollision: true);
        var player = new PlayerController { Position = new Vector2(3300f, 377f) };
        fixture.AddChild(player);

        await WaitUntil(tree, player.IsOnFloor, "player on one-way platform");
        SetAction("move_down", true);
        SetAction("jump", true);
        await WaitUntil(tree, () => player.Position.Y > 385f, "drop through one-way platform");
        SetAction("move_down", false);
        SetAction("jump", false);
        await WaitUntil(tree, player.IsOnFloor, "player on solid floor below platform");

        SetAction("jump", true);
        await WaitUntil(tree, () => player.Velocity.Y < -350f, "jump launch");
        float heldVelocity = player.Velocity.Y;
        SetAction("jump", false);
        await WaitUntil(tree, () => player.Velocity.Y > heldVelocity * 0.60f, "jump cut on release");
        Require(player.Velocity.Y < -140f, "jump cut must occur during early ascent");
        await WaitUntil(tree, player.IsOnFloor, "player to land after jump cut");

        SetAction("dodge", true);
        await WaitUntil(tree, () => player.State == PlayerState.Dodge, "dodge start");
        SetAction("dodge", false);
        float started = player.BuildDefenseSnapshot().DodgeStartedAtSec;
        await WaitUntil(tree, () => CombatClock.UnscaledNowSeconds - started >= 0.17f, "normal dodge window");
        player.TryReceiveEnemyAttack(15f, out var dodge);
        Require(dodge.Result == DefenseResult.Dodged && dodge.DamageToHp == 0f &&
            dodge.TimeResourceRefund == 0f, "late dodge must avoid damage without refund");
        await WaitUntil(tree, () => player.State != PlayerState.Dodge, "dodge end");
        SetAction("dodge", true);
        await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
        Require(!player.IsDodgeReady && player.State != PlayerState.Dodge, "dodge cooldown must prevent chaining");
        SetAction("dodge", false);
        await WaitUntil(tree, () => player.IsDodgeReady, "dodge cooldown expiry");

        player.ResetTo(new Vector2(3550f, 477f));
        var boss = new TowerAdjudicatorBoss { Position = new Vector2(3620f, 450f) };
        fixture.AddChild(boss);
        player.Windows.EnemyInitialDelaySeconds = 0f;
        boss.Bind(player, player.Windows);
        await WaitUntil(tree, () => boss.State == EnemyState.Telegraph, "combo target in windup");
        boss.SetPhysicsProcess(false);
        var hits = new System.Collections.Generic.List<float>();
        var posture = new System.Collections.Generic.List<float>();
        player.AttackLanded += cue => hits.Add(cue.Damage);
        boss.PostureReduced += cue => posture.Add(cue.Amount);
        for (int step = 1; step <= 3; step++)
        {
            SetAction("move_right", true);
            SetAction("attack", true);
            await WaitUntil(tree, () => player.State == PlayerState.Attack, "combo attack");
            Require(player.ComboStep == step, $"expected combo step {step}");
            SetAction("attack", false);
            SetAction("move_right", false);
            SetAction("move_left", true);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.PhysicsFrame);
            await WaitUntil(tree, () => hits.Count >= step, "combo hit");
            Require(player.Facing == 1 && hits[step - 1] == (step == 3 ? 2f : 1f),
                $"combo step {step} facing or damage mismatch");
            Require(posture.Count == step && posture[step - 1] == (step == 1 ? 6f : step == 2 ? 8f : 14f),
                $"combo step {step} posture mismatch");
            SetAction("move_left", false);
            await WaitUntil(tree, () => player.State != PlayerState.Attack, "combo recovery");
        }
        fixture.QueueFree();
        arena.ProcessMode = Node.ProcessModeEnum.Inherit;
        GD.Print("[Smoke] PASS player handling (late dodge, cooldown, 1-2-3 combo, locked facing, jump cut, platform drop)");
    }

    private static async Task<TitleScreen> CheckRoutes(SceneTree tree)
    {
        var guardianArena = (TestArena)tree.CurrentScene;
        var session = tree.Root.GetNode<RunSession>("RunSession");
        var (player, timeSlow) = GetResources(guardianArena);
        var guardian = guardianArena.GetNode<RuinGuardianBoss>("Boss");
        await WaitUntil(tree, () => guardian.State != EnemyState.Spawn, "guardian to spawn");

        player.Position = new Vector2(TestArena.BossBoundaryX + 10f, 537f);
        await WaitUntil(tree, () => guardianArena.GetNode<RuinEnvironmentLayer>("RuinEnvironment")
            .GetGateState("BossBoundary") == RuinGateState.Locked, "guardian trial to start");
        Require(guardian.TakeDamage(guardian.MaxHp + 1f) && guardian.IsDefeated, "guardian must be defeated");
        await DepleteExitResources(tree, guardianArena, session);
        player.Position = new Vector2(TestArena.VictoryBoundaryX + 20f, 537f);
        var approach = await Next<FormalStage>(tree, guardianArena);
        SetAction("time_slow", false);
        Require(approach.SceneFilePath == "res://Scenes/TowerApproachEncounter.tscn",
            "guardian exit must reach TowerApproachEncounter");
        RequireFullResources(tree, approach, session);
        Require(tree.GetNodeCountInGroup(EnemyProjectile.GroupName) == 0,
            "Tower Approach must start without inherited projectiles");

        var encounter = approach.GetNode<LockGateEncounterController>("LockGateEncounter");
        var approachRoster = approach.GetNode<StageEnemyRoster>("EnemyRoster");
        var approachPlayer = GetResources(approach).Player;
        Require(encounter.TotalWaves == 4, "Tower Approach must have four waves");
        EncounterSpawnTelegraphCue? lastBeacon = null;
        encounter.SpawnTelegraphStarted += cue => lastBeacon = cue;
        for (int wave = 1; wave <= 4; wave++)
        {
            int expectedWave = wave;
            await WaitUntil(tree, () => encounter.CurrentWaveNumber == expectedWave, $"Tower Approach wave {wave}");
            Require(encounter.PendingWaveSpawns.Count == 0, "spawn beacons must clear on wave arrival");
            LockGateEncounterSmoke.DefeatAllAliveEnemies(approachRoster, approachPlayer);
            if (wave < encounter.TotalWaves)
            {
                await WaitUntil(tree, () => encounter.IsWaitingForNextWave, "spawn beacon window");
                Require(lastBeacon is { } beacon && beacon.Spawns.Count > 0 &&
                    beacon.Spawns == encounter.PendingWaveSpawns, "next wave must publish its immutable spawn cue");
                await WaitUntil(tree, () => encounter.NextWaveSpawnProgress > 0.1f, "spawn beacon countdown");
            }
        }
        await WaitUntil(tree, () => encounter.IsEncounterCleared &&
            approach.GetNode<RuinEnvironmentLayer>("RuinEnvironment").GetGateState("Exit") == RuinGateState.Unlocked,
            "Tower Approach exit to unlock");

        await DepleteExitResources(tree, approach, session);
        approachPlayer.Position = new Vector2(approach.ActiveExitGateX + 12f, FormalStage.FloorY - 23f);
        await WaitUntil(tree, () => !session.HasPlayerState, "Tower Approach exit to clear the checkpoint");
        SetAction("time_slow", false);
        var tower = await Next<TowerThroneRoom>(tree, approach);
        CheckFreshAttempt(tree, tower, session);

        var boss = await WakeTower(tree, tower);
        (player, timeSlow) = GetResources(tower);
        SetAction("time_slow", true);
        await WaitUntil(tree, () => timeSlow.Active, "Tower time slow activation");
        SendKey(Key.Escape, true);
        await WaitUntil(tree, () => tree.Paused, "Tower pause via Escape");
        SendKey(Key.Escape, false);
        Require(Engine.TimeScale == 1.0 && !timeSlow.Active, "Tower pause must release time slow");
        SetAction("time_slow", false);
        var pause = tower.GetNode<PauseMenuOverlay>("PauseMenuLayer");
        SendButton(JoyButton.B);
        await WaitUntil(tree, () => !tree.Paused && !pause.Visible, "Tower resume via controller");

        // Crossed skill hits exercise the live boss's public posture contract without waiting through the duel.
        Vector2 rear = boss.GlobalPosition - new Vector2(boss.Facing * 48f, 0f);
        for (int i = 0; i < 7; i++)
            boss.TakeHit(new EnemyHitContext(1f, rear, new Vector2(boss.Facing, 0f),
                IsDirectionalSkill: true, CrossedTargetCenterline: true));
        Require(boss.IsPostureBroken, "Tower R reset must start during a live posture break");
        await WaitUntil(tree, () => player.State != PlayerState.Dodge, "resume input dodge to finish");
        int posturePunishes = 0;
        player.PosturePunished += cue =>
        {
            Require(cue.Damage == 4f, "a live skill must deal double damage in the break window");
            posturePunishes++;
        };
        for (int i = 0; i < 2; i++)
        {
            await WaitUntil(tree, () => player.IsSkillReady, "posture punish skill ready");
            player.Position = new Vector2(boss.GlobalPosition.X - 130f, FormalStage.FloorY - 23f);
            float hpBefore = boss.Hp;
            SetAction("move_right", true);
            SetAction("skill", true);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
            SetAction("skill", false);
            await WaitUntil(tree, () => boss.Hp < hpBefore, "live skill during posture break");
            SetAction("move_right", false);
            Require(boss.Hp == hpBefore - 4f && posturePunishes == 1,
                "only the first live punish may emit the posture punish cue");
            if (i == 0)
                Require(timeSlow.IsCinematicSlowActive, "the first live punish must activate cinematic slow");
        }
        GD.Print("[Smoke] PASS live posture punish (double damage, one cue and cinematic slow per break)");
        player.RestoreHp(35f);
        session.SavePlayerHp(player.Hp);
        timeSlow.AddResource(-50f);
        var beforeReset = tower;
        SendKey(Key.R, true);
        tower = await Next<TowerThroneRoom>(tree, beforeReset);
        SendKey(Key.R, false);
        Require(!GodotObject.IsInstanceValid(boss), "Tower R reset must free the broken boss");
        CheckFreshAttempt(tree, tower, session);
        boss = await WakeTower(tree, tower);
        Require(boss.Posture == boss.MaxPosture && boss.Hp == boss.MaxHp && boss.Phase == 1,
            "Tower R reset must restore phase one and full boss resources");

        // Preserve the phase-one volley and phase-two death-to-victory sequence.
        await WaitUntil(tree, () => tree.GetNodeCountInGroup(EnemyProjectile.GroupName) > 0, "Tower blade volley");
        var (hazard, blade) = await PrepareLiveHazards(tree, tower, boss);
        Require(boss.TakeDamage(boss.MaxHp + 1f) && boss.IsDefeated, "Tower boss must be defeated");
        GetResources(tower).Player.Position = new Vector2(1260f, 535f);
        var victory = await Next<VictoryScreen>(tree, tower);
        SetAction("time_slow", false);
        RequireCleanExit(tree, hazard, blade, "Tower victory exit");
        Require(victory.Report is { Mode: CombatRunMode.FullTrial, Retries: >= 1, PostureBreaks: >= 1,
            ElapsedCombatSeconds: > 0d }, "Victory must bind the accumulated full-trial report");

        session.SavePlayerHp(35f);
        SendKey(Key.R, true);
        tower = await Next<TowerThroneRoom>(tree, victory);
        SendKey(Key.R, false);
        CheckFreshAttempt(tree, tower, session);

        Require(!session.Telemetry.HasCombat && session.Telemetry.Snapshot().Mode == CombatRunMode.BossChallenge,
            "Victory rematch must start a fresh boss challenge report");

        // Exercise the displayed button separately from the keyboard shortcut.
        Require(tree.ChangeSceneToFile("res://Scenes/Victory.tscn") == Error.Ok, "Victory fixture must load");
        victory = await Next<VictoryScreen>(tree, tower);
        session.SavePlayerHp(35f);
        SendButton(JoyButton.A);
        tower = await Next<TowerThroneRoom>(tree, victory);
        CheckFreshAttempt(tree, tower, session);

        boss = await WakeTower(tree, tower);
        (hazard, blade) = await PrepareLiveHazards(tree, tower, boss);
        session.SavePlayerHp(35f);
        beforeReset = tower;
        SendKey(Key.R, true);
        tower = await Next<TowerThroneRoom>(tree, beforeReset);
        SendKey(Key.R, false);
        SetAction("time_slow", false);
        RequireCleanExit(tree, hazard, blade, "Tower R reset");
        CheckFreshAttempt(tree, tower, session);

        boss = await WakeTower(tree, tower);
        (hazard, blade) = await PrepareLiveHazards(tree, tower, boss);
        session.SavePlayerHp(35f);
        SendKey(Key.Escape, true);
        await WaitUntil(tree, () => tree.Paused, "pause while Tower hazards are still active");
        SendKey(Key.Escape, false);
        Require(hazard.IsActive && !blade.IsConsumed && Engine.TimeScale == 1.0 && !GetResources(tower).TimeSlow.Active,
            "Tower pause must release time slow while the shockwave and blade are still active");
        SetAction("time_slow", false);
        var title = await ReturnToTitle(tree, tower);
        RequireCleanExit(tree, hazard, blade, "Tower return to title");
        Require(!session.HasPlayerState, "Tower return to title must clear the saved checkpoint");
        SendKey(Key.Enter);
        var tutorial = await Next<TutorialStage>(tree, title);
        Require(tutorial.SceneFilePath == "res://Scenes/Tutorial/Movement.tscn", "Title must start the movement tutorial");

        title = await ReturnToTitle(tree, tutorial);
        session.SavePlayerHp(35f);
        SendKey(Key.Down);
        SendKey(Key.Enter);
        guardianArena = await Next<TestArena>(tree, title);
        RequireFullResources(tree, guardianArena, session);

        title = await ReturnToTitle(tree, guardianArena);
        session.SavePlayerHp(35f);
        var click = new Vector2(220f, 460f);
        tree.Root.PushInput(new InputEventMouseMotion { Position = click, GlobalPosition = click }, inLocalCoords: true);
        tree.Root.PushInput(new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = true, Position = click, GlobalPosition = click
        }, inLocalCoords: true);
        tower = await Next<TowerThroneRoom>(tree, title);
        CheckFreshAttempt(tree, tower, session);
        return await ReturnToTitle(tree, tower);
    }

    private static async Task DepleteExitResources(SceneTree tree, Node stage, RunSession session)
    {
        var (player, timeSlow) = GetResources(stage);
        player.RestoreHp(35f);
        player.Windows.PerfectGuardSeconds = -0.1f;
        SetAction("block", true);
        await WaitUntil(tree, () => player.State == PlayerState.Block, $"{stage.Name} exit guard setup");
        player.TryReceiveEnemyAttack(15f, BossAttackKind.Normal, out _);
        SetAction("block", false);
        SetAction("time_slow", true);
        await WaitUntil(tree, () => timeSlow.Active && timeSlow.Resource < timeSlow.Config.MaxResource,
            $"{stage.Name} exit time resource depletion");
        Require(player.Hp < player.MaxHp && player.Guard < player.MaxGuard, $"{stage.Name} exit must start with depleted HP and guard");
        session.SavePlayerHp(player.Hp);
    }

    private static async Task<TitleScreen> ReturnToTitle(SceneTree tree, Node stage)
    {
        if (!tree.Paused)
            stage.GetNode<PauseMenuOverlay>("PauseMenuLayer").Open();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        SendButton(JoyButton.DpadUp);
        SendButton(JoyButton.A);
        return await Next<TitleScreen>(tree, stage);
    }

    private static async Task<(TowerShockwave Wave, EnemyProjectile Blade)> PrepareLiveHazards(
        SceneTree tree, TowerThroneRoom tower, TowerAdjudicatorBoss boss)
    {
        Require(boss.TakeDamage(30f) && boss.Phase == 2, "Tower overload must start before hazard setup");
        await WaitUntil(tree, () => boss.IsLaunchingGroundShockwave, "Tower ground shockwave");
        var timeSlow = GetResources(tower).TimeSlow;
        SetAction("time_slow", true);
        TowerShockwave? wave = null;
        EnemyProjectile? blade = null;
        await WaitUntil(tree, () =>
        {
            wave = null;
            blade = null;
            foreach (Node child in tower.GetChildren())
            {
                if (child is TowerShockwave { IsActive: true } activeWave)
                    wave = activeWave;
                if (child is EnemyProjectile { IsConsumed: false } activeBlade && activeBlade.SourceEnemy == boss)
                    blade = activeBlade;
            }
            return timeSlow.Active && timeSlow.Resource < timeSlow.Config.MaxResource && wave is not null && blade is not null;
        }, "Tower shockwave and paired blades during active time slow");
        return (wave!, blade!);
    }

    private static void RequireCleanExit(SceneTree tree, TowerGroundHazard hazard, EnemyProjectile blade, string route)
    {
        Require(!GodotObject.IsInstanceValid(hazard) && !GodotObject.IsInstanceValid(blade) &&
            tree.GetNodeCountInGroup(EnemyProjectile.GroupName) == 0 && Engine.TimeScale == 1.0 && !tree.Paused,
            $"{route} must free the shockwave and blade and restore normal time");
    }

    private static async Task<TowerAdjudicatorBoss> WakeTower(SceneTree tree, TowerThroneRoom tower)
    {
        GetResources(tower).Player.Position = new Vector2(90f, 537f);
        var roster = tower.GetNode<StageEnemyRoster>("EnemyRoster");
        await WaitUntil(tree, () => roster.PrimaryBoss is TowerAdjudicatorBoss { State: not EnemyState.Spawn },
            "Tower boss to wake past its entrance");
        return (TowerAdjudicatorBoss)roster.PrimaryBoss!;
    }

    private static void CheckFreshAttempt(SceneTree tree, TowerThroneRoom tower, RunSession session)
    {
        RequireFullResources(tree, tower, session);
        Require(tower.GetNode<StageEnemyRoster>("EnemyRoster").PrimaryBoss is null,
            "Tower attempt must start outside the gate with a dormant boss");
        Require(tree.GetNodeCountInGroup(EnemyProjectile.GroupName) == 0,
            "fresh attempt must not inherit projectiles");
    }

    private static void RequireFullResources(SceneTree tree, Node stage, RunSession session)
    {
        var (player, timeSlow) = GetResources(stage);
        Require(!session.HasPlayerState && !player.IsDown && player.Hp == player.MaxHp &&
            player.Guard == player.MaxGuard && timeSlow.Resource == timeSlow.Config.MaxResource &&
            !timeSlow.Active && Engine.TimeScale == 1.0 && !tree.Paused,
            $"{stage.SceneFilePath} must start with full HP, guard and time (HP={player.Hp}, guard={player.Guard}, " +
            $"time={timeSlow.Resource}, saved={session.HasPlayerState}, active={timeSlow.Active}, scale={Engine.TimeScale})");
    }

    private static (PlayerController Player, TimeSlowManager TimeSlow) GetResources(Node node)
        => (node.GetNode<PlayerController>("Player"), node.GetNode<TimeSlowManager>("TimeSlowManager"));

    private static async Task<T> Next<T>(SceneTree tree, Node previous) where T : Node
    {
        await WaitUntil(tree, () => tree.CurrentScene is { } current && current != previous,
            $"scene change from {previous.SceneFilePath} to {typeof(T).Name}");
        return tree.CurrentScene as T
            ?? throw new InvalidOperationException($"expected {typeof(T).Name}, reached {tree.CurrentScene.SceneFilePath}");
    }

    private static async Task WaitUntil(SceneTree tree, Func<bool> condition, string expected)
    {
        ulong deadline = Time.GetTicksMsec() + 6000;
        while (!condition() && Time.GetTicksMsec() < deadline)
            await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(condition(), $"timed out waiting for {expected}");
    }

    private static void SendKey(Key key, bool pressed)
    {
        Godot.Input.ParseInputEvent(new InputEventKey { PhysicalKeycode = key, Keycode = key, Pressed = pressed });
        Godot.Input.FlushBufferedEvents();
    }

    private static void SendKey(Key key)
    {
        SendKey(key, true);
        SendKey(key, false);
    }

    private static void SendButton(JoyButton button)
    {
        Godot.Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = button, Pressed = true });
        Godot.Input.FlushBufferedEvents();
        Godot.Input.ParseInputEvent(new InputEventJoypadButton { ButtonIndex = button, Pressed = false });
        Godot.Input.FlushBufferedEvents();
    }

    private static void SetAction(string action, bool pressed)
    {
        Godot.Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = pressed });
        Godot.Input.FlushBufferedEvents();
    }

    private static void Require(bool condition, string reason)
    {
        if (!condition)
            throw new InvalidOperationException(reason);
    }
}
