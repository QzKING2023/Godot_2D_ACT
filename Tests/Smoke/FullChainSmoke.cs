using System;
using System.Collections.Generic;
using ACTSpike.ACT.Audio;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Arena;

/// <summary>
/// Full-chain headless smoke verifier for Ticket #7:
/// verifies Title -> ACT_SMOKE=1 -> CoreLoop entry, all .tscn scenes loading/instantiating/tearing down
/// without leaks, scene progression links, non-empty procedural PCM16 buffers, and exit/reset TimeScale hygiene.
/// </summary>
public static class FullChainSmoke
{
    private sealed record SceneSpec(
        string Path,
        Type ExpectedRootType,
        bool ExpectGameplayNodes,
        string? ExpectedNextScene = null);

    private static readonly SceneSpec[] CanonicalScenes =
    {
        new("res://Scenes/Title.tscn", typeof(TitleScreen), ExpectGameplayNodes: false),
        new("res://Scenes/Tutorial/Movement.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/Attack.tscn"),
        new("res://Scenes/Tutorial/Attack.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/Skill.tscn"),
        new("res://Scenes/Tutorial/Skill.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/Defense.tscn"),
        new("res://Scenes/Tutorial/Defense.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/Dodge.tscn"),
        new("res://Scenes/Tutorial/Dodge.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/PerfectDefense.tscn"),
        new("res://Scenes/Tutorial/PerfectDefense.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/DelayedArea.tscn"),
        new("res://Scenes/Tutorial/DelayedArea.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/TimeSlow.tscn"),
        new("res://Scenes/Tutorial/TimeSlow.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/Tutorial/Combat.tscn"),
        new("res://Scenes/Tutorial/Combat.tscn", typeof(TutorialStage), ExpectGameplayNodes: true, "res://Scenes/FormalRoute.tscn"),
        new("res://Scenes/FormalRoute.tscn", typeof(FormalStage), ExpectGameplayNodes: true, "res://Scenes/FormalEncounter.tscn"),
        new("res://Scenes/FormalEncounter.tscn", typeof(FormalStage), ExpectGameplayNodes: true, "res://Scenes/CoreLoop.tscn"),
        new("res://Scenes/CoreLoop.tscn", typeof(TestArena), ExpectGameplayNodes: true),
        new("res://Scenes/TowerApproachEncounter.tscn", typeof(FormalStage), ExpectGameplayNodes: true, "res://Scenes/TowerThroneRoom.tscn"),
        new("res://Scenes/TowerThroneRoom.tscn", typeof(TowerThroneRoom), ExpectGameplayNodes: true, "res://Scenes/Victory.tscn"),
        new("res://Scenes/Victory.tscn", typeof(VictoryScreen), ExpectGameplayNodes: false)
    };

    private static bool _checkingScenes;

    /// <summary>Runs full-chain scene, audio buffer, and entry verification on startup.</summary>
    [SmokeProbe(10)]
    public static void Check(Node host, Action<string> fail)
    {
        if (_checkingScenes)
        {
            fail("full-chain: recursive SmokeTest spawned during child scene probe");
            return;
        }

        _checkingScenes = true;
        var failures = new List<string>();
        try
        {
            CheckTitleSmokeEntry(failures);
            CheckSceneInventoryCoverage(failures);
            CheckAllScenesInstantiateAndTeardown(host, failures);
            CheckStageTeardownResetsTimeScale(host, failures);
            CheckProceduralAudioBuffersNonEmpty(failures);
            CheckAuthoredConfig(host, failures);
        }
        finally
        {
            _checkingScenes = false;
        }

        if (failures.Count == 0)
        {
            GD.Print($"[Smoke] PASS full-chain ({CanonicalScenes.Length} scenes, Title->CoreLoop smoke entry, PCM buffers non-empty, TimeScale=1.0)");
            return;
        }

        foreach (string reason in failures)
            fail($"full-chain: {reason}");
    }

    private static void CheckAuthoredConfig(Node host, List<string> failures)
    {
        var authoredWindows = GD.Load<CombatWindowConfig>("res://Resources/Config/default_combat_windows.tres");
        var authoredTime = GD.Load<TimeSlowConfig>("res://Resources/Config/default_time_slow.tres");
        var windows = CombatConfigLoader.LoadWindows();
        var time = CombatConfigLoader.LoadTimeSlow();
        var livePlayer = host.GetNode<PlayerController>("Player");
        if (authoredWindows is null || authoredTime is null ||
            windows == authoredWindows || time == authoredTime ||
            windows.PerfectDodgeSeconds != livePlayer.Windows.PerfectDodgeSeconds ||
            time.SkillResourceCost != livePlayer.TimeSlow.SkillResourceCost)
            failures.Add("arena must load independent copies of authored combat windows and time slow");

        var firstMoves = CombatConfigLoader.LoadTowerMoves();
        var secondMoves = CombatConfigLoader.LoadTowerMoves();
        if (firstMoves.Posture == secondMoves.Posture ||
            firstMoves.GroundShockwave is not { Damage: 24f, TelegraphSeconds: 0.76f } shockwave ||
            shockwave == secondMoves.GroundShockwave ||
            firstMoves.ChargedCleave is not { GuardDamageMultiplier: 1.8f })
            failures.Add("tower move asset must load independent nested tuning");

        var firstWaves = CombatConfigLoader.LoadEncounterWaves();
        var secondWaves = CombatConfigLoader.LoadEncounterWaves();
        if (firstWaves.StandardWaves.Count != 3 || firstWaves.TowerApproachWaves.Count != 4 ||
            firstWaves.StandardWaves[0].Spawns.Count != 2 ||
            firstWaves.StandardWaves[0].Spawns[0] == secondWaves.StandardWaves[0].Spawns[0] ||
            firstWaves.TowerApproachWaves[3].Spawns.Count != 5)
            failures.Add("encounter asset must load both wave sequences and independent spawn entries");
    }

    /// <summary>Verifies no Engine.TimeScale or pause-state leak remains before reporting ALL PASS or exiting.</summary>
    public static void CheckExitHygiene(Node host, TimeSlowManager timeSlow, Action<string> fail)
    {
        if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
            fail($"full-chain exit hygiene: Engine.TimeScale leaked at {Engine.TimeScale:0.000}");

        if (host.GetTree().Paused)
            fail("full-chain exit hygiene: SceneTree remained paused");

        if (timeSlow.Active)
            fail("full-chain exit hygiene: TimeSlowManager remained active");

        if (!TitleScreen.EnteredFromTitleInSmoke)
            fail("full-chain exit hygiene: did not enter CoreLoop from Title.tscn under ACT_SMOKE=1");
    }

    /// <summary>Verifies a freshly reset arena restored clean Engine.TimeScale, pause state, and actor/resource state.</summary>
    public static bool CheckPostResetHygiene(
        Node arena,
        PlayerController player,
        Enemy.EnemyController enemy,
        TimeSlowManager timeSlow,
        out string? failureReason)
    {
        if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
        {
            failureReason = $"Engine.TimeScale leaked after R reset ({Engine.TimeScale:0.000})";
            return false;
        }

        if (arena.GetTree().Paused)
        {
            failureReason = "SceneTree remained paused after R reset";
            return false;
        }

        if (player.IsDown || !Mathf.IsEqualApprox(player.Hp, player.MaxHp))
        {
            failureReason = $"player state not reset cleanly (IsDown={player.IsDown}, Hp={player.Hp}/{player.MaxHp})";
            return false;
        }

        if (enemy.IsDefeated || !Mathf.IsEqualApprox(enemy.Hp, enemy.MaxHp))
        {
            failureReason = $"enemy state not reset cleanly (IsDefeated={enemy.IsDefeated}, Hp={enemy.Hp}/{enemy.MaxHp})";
            return false;
        }

        if (enemy is RuinGuardianBoss guardian &&
            (guardian.Phase != 1 || guardian.IsPhaseTwo || guardian.IsInvulnerable))
        {
            failureReason = $"RuinGuardianBoss phase state not reset cleanly (Phase={guardian.Phase}, Invuln={guardian.IsInvulnerable})";
            return false;
        }

        if (timeSlow.Active || !Mathf.IsEqualApprox(timeSlow.Resource, timeSlow.Config.MaxResource))
        {
            failureReason = $"TimeSlow not reset cleanly (Active={timeSlow.Active}, Resource={timeSlow.Resource})";
            return false;
        }

        if (arena.GetNodeOrNull<StageEnemyRoster>("EnemyRoster") is { } roster &&
            roster.AttackCoordinator.TotalActiveCount != 0)
        {
            failureReason = $"AttackCoordinator leaked active tokens after R reset (count={roster.AttackCoordinator.TotalActiveCount})";
            return false;
        }

        failureReason = null;
        return true;
    }

    private static void CheckTitleSmokeEntry(List<string> failures)
    {
        string mainScene = ProjectSettings.GetSetting("application/run/main_scene").AsString();
        if (mainScene != "res://Scenes/Title.tscn")
            failures.Add($"main_scene expected 'res://Scenes/Title.tscn', got '{mainScene}'");

        if (!TitleScreen.EnteredFromTitleInSmoke)
            failures.Add("TitleScreen did not redirect into CoreLoop under ACT_SMOKE=1");
    }

    private static void CheckSceneInventoryCoverage(List<string> failures)
    {
        var discovered = new HashSet<string>(StringComparer.Ordinal);
        CollectSceneFiles("res://Scenes", discovered);

        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (SceneSpec spec in CanonicalScenes)
            expected.Add(spec.Path);

        foreach (string path in discovered)
        {
            if (!expected.Contains(path))
                failures.Add($"scene file on disk not covered by FullChainSmoke: {path}");
        }

        foreach (string path in expected)
        {
            if (!discovered.Contains(path))
                failures.Add($"canonical scene missing from disk: {path}");
        }
    }

    private static void CollectSceneFiles(string dirPath, HashSet<string> results)
    {
        using DirAccess? dir = DirAccess.Open(dirPath);
        if (dir is null) return;

        dir.ListDirBegin();
        while (true)
        {
            string entry = dir.GetNext();
            if (string.IsNullOrEmpty(entry)) break;
            if (entry.StartsWith(".", StringComparison.Ordinal)) continue;

            string fullPath = $"{dirPath}/{entry}";
            if (dir.CurrentIsDir())
            {
                CollectSceneFiles(fullPath, results);
                continue;
            }

            if (entry.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase))
                results.Add(fullPath);
        }
        dir.ListDirEnd();
    }

    private static void CheckAllScenesInstantiateAndTeardown(Node host, List<string> failures)
    {
        Camera2D? previousCamera = host.GetViewport()?.GetCamera2D();
        var probeHost = new Node { Name = "FullChainSceneProbeHost" };
        host.AddChild(probeHost);

        try
        {
            foreach (SceneSpec spec in CanonicalScenes)
            {
                var packed = GD.Load<PackedScene>(spec.Path);
                if (packed is null)
                {
                    failures.Add($"failed to load PackedScene '{spec.Path}'");
                    continue;
                }

                Node instance = packed.Instantiate();
                try
                {
                    probeHost.AddChild(instance);

                    if (!spec.ExpectedRootType.IsInstanceOfType(instance))
                    {
                        failures.Add($"{spec.Path} root type expected {spec.ExpectedRootType.Name}, got {instance.GetType().Name}");
                    }

                    VerifyProgressionLink(spec, instance, failures);
                    VerifyMountedSceneChildren(spec, instance, failures);

                    if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
                        failures.Add($"{spec.Path} mutated Engine.TimeScale on mount ({Engine.TimeScale:0.000})");

                    if (probeHost.GetTree().Paused)
                        failures.Add($"{spec.Path} left SceneTree paused on mount");
                }
                catch (Exception ex)
                {
                    failures.Add($"{spec.Path} threw {ex.GetType().Name}: {ex.Message}");
                }
                finally
                {
                    if (instance.GetParent() == probeHost)
                        probeHost.RemoveChild(instance);
                    instance.Free();

                    if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
                        failures.Add($"{spec.Path} leaked Engine.TimeScale on teardown ({Engine.TimeScale:0.000})");
                }
            }
        }
        finally
        {
            if (probeHost.GetParent() == host)
                host.RemoveChild(probeHost);
            probeHost.Free();
            previousCamera?.MakeCurrent();
        }
    }

    private static void VerifyProgressionLink(SceneSpec spec, Node instance, List<string> failures)
    {
        if (spec.ExpectedNextScene is null) return;

        string? actualNext = instance switch
        {
            TutorialStage tutorial => tutorial.NextScene,
            FormalStage formal => formal.NextScene,
            TowerThroneRoom tower => tower.NextScene,
            _ => null
        };

        if (actualNext != spec.ExpectedNextScene)
            failures.Add($"{spec.Path} NextScene expected '{spec.ExpectedNextScene}', got '{actualNext ?? "null"}'");
    }

    private static void VerifyMountedSceneChildren(SceneSpec spec, Node instance, List<string> failures)
    {
        if (instance.GetNodeOrNull<RuinEnvironmentLayer>("RuinEnvironment") is null)
            failures.Add($"{spec.Path} missing RuinEnvironmentLayer");

        if (instance is TestArena && instance.GetNodeOrNull<SmokeTest>("SmokeTest") is not null)
            failures.Add($"{spec.Path} probe unexpectedly spawned nested SmokeTest");

        if (!spec.ExpectGameplayNodes) return;

        if (instance.GetNodeOrNull<PlayerController>("Player") is null)
            failures.Add($"{spec.Path} missing PlayerController");
        if (instance.GetNodeOrNull<TimeSlowManager>("TimeSlowManager") is null)
            failures.Add($"{spec.Path} missing TimeSlowManager");
        if (instance.GetNodeOrNull<StageEnemyRoster>("EnemyRoster") is null)
            failures.Add($"{spec.Path} missing StageEnemyRoster");
        if (instance.GetNodeOrNull<CombatFeedbackLayer>("CombatFeedbackLayer") is null)
            failures.Add($"{spec.Path} missing CombatFeedbackLayer");
        if (instance.GetNodeOrNull<CombatHud>("HUDLayer/HUD") is null)
            failures.Add($"{spec.Path} missing HUDLayer/HUD");
        if (instance.GetNodeOrNull<PauseMenuOverlay>("PauseMenuLayer") is null)
            failures.Add($"{spec.Path} missing PauseMenuLayer");
        if (instance.GetNodeOrNull<CombatAudioController>("CombatAudio") is null)
            failures.Add($"{spec.Path} missing CombatAudioController");
        if (instance is FormalStage { HasEnemy: true } &&
            instance.GetNodeOrNull<LockGateEncounterController>("LockGateEncounter") is null)
            failures.Add($"{spec.Path} missing LockGateEncounterController");
    }

    private static void CheckStageTeardownResetsTimeScale(Node host, List<string> failures)
    {
        var packed = GD.Load<PackedScene>("res://Scenes/Tutorial/TimeSlow.tscn");
        if (packed is null)
        {
            failures.Add("failed to load TimeSlow.tscn for teardown TimeScale check");
            return;
        }

        Camera2D? previousCamera = host.GetViewport()?.GetCamera2D();
        Node stage = packed.Instantiate();
        host.AddChild(stage);
        try
        {
            var timeSlow = stage.GetNodeOrNull<TimeSlowManager>("TimeSlowManager");
            if (timeSlow is null)
            {
                failures.Add("TimeSlow.tscn missing TimeSlowManager");
                return;
            }

            Godot.Input.ParseInputEvent(new InputEventAction { Action = "time_slow", Pressed = true });
            Godot.Input.FlushBufferedEvents();
            timeSlow._Process(0.016);

            if (!timeSlow.Active || Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
                failures.Add("TimeSlow.tscn probe failed to engage Engine.TimeScale");
        }
        finally
        {
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "time_slow", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            if (stage.GetParent() == host)
                host.RemoveChild(stage);
            stage.Free();
            previousCamera?.MakeCurrent();
        }

        if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
            failures.Add($"Engine.TimeScale leaked after TimeSlow stage teardown: {Engine.TimeScale:0.000}");
    }

    private static void CheckProceduralAudioBuffersNonEmpty(List<string> failures)
    {
        foreach (CombatSfxId id in Enum.GetValues<CombatSfxId>())
        {
            short[] pcm = ProceduralSfxBank.GeneratePcm16(id);
            AudioStreamWav stream = ProceduralSfxBank.GetStream(id);
            if (pcm.Length == 0 || stream.Data.Length == 0)
                failures.Add($"audio cue {id} produced empty buffer (pcm={pcm.Length}, wavBytes={stream.Data.Length})");
        }
    }

    /// <summary>Verifies pause clock freeze, 0.35x dual-track clock ratio, and unscaled player dodge compensation.</summary>
    [SmokeProbe(130)]
    public static void CheckPauseAndTimeSlowContracts(Node host, Action<string> fail)
    {
        var failures = new List<string>();
        CheckPauseFreezeAndDualTrackClock(host, failures);
        if (failures.Count == 0)
        {
            GD.Print("[Smoke] PASS pause/time-slow dual-track (CombatClock pause freeze, 0.35x WorldNow ratio, unscaled player dodge compensation)");
            return;
        }

        foreach (string reason in failures)
            fail($"full-chain: {reason}");
    }

    private static void CheckPauseFreezeAndDualTrackClock(Node host, List<string> failures)
    {
        const float floorY = 560f;
        var stage = new Node2D { Name = "CombatClockProbeStage" };
        var floor = new StaticBody2D
        {
            Name = "ProbeFloor",
            Position = new Vector2(640f, floorY + 20f),
            CollisionLayer = CombatCollisionMasks.WorldGeometry,
            CollisionMask = CombatCollisionMasks.None
        };
        floor.AddChild(new CollisionShape2D
        {
            Shape = new RectangleShape2D { Size = new Vector2(1200f, 40f) }
        });

        var windows = new CombatWindowConfig
        {
            BossSpawnSeconds = 0f,
            EnemyInitialDelaySeconds = 0f,
            NormalAttackTelegraphSeconds = 1.0f,
            DodgeSeconds = 0.25f
        };
        var timeSlow = new TimeSlowManager { Name = "ProbeTimeSlow", Config = new TimeSlowConfig() };
        var player = new PlayerController
        {
            Name = "ProbePlayer",
            Position = new Vector2(400f, floorY - 23f),
            Windows = windows,
            TimeSlow = timeSlow.Config
        };
        var enemy = new EnemyController
        {
            Name = "ProbeEnemy",
            Position = new Vector2(480f, floorY - 50f)
        };

        stage.AddChild(floor);
        stage.AddChild(timeSlow);
        stage.AddChild(player);
        stage.AddChild(enemy);
        var pauseMenu = PauseMenuOverlay.Attach(stage, timeSlow);
        host.AddChild(stage);

        try
        {
            // 1. PauseMenuOverlay.Open() -> OS.DelayMsec(80) -> Close(): clocks freeze & telegraph does not advance
            enemy.Bind(player, windows);
            enemy._PhysicsProcess(0.016); // Spawn -> Idle
            enemy._PhysicsProcess(0.016); // Idle -> Telegraph
            if (enemy.State != EnemyState.Telegraph)
                failures.Add($"CombatClock pause probe enemy failed to enter Telegraph (state={enemy.State})");

            OS.DelayMsec(20);
            pauseMenu.Open();
            ulong unscaledBefore = CombatClock.UnscaledNowMsec;
            ulong worldBefore = CombatClock.WorldNowMsec;
            float progressBefore = enemy.TelegraphProgress;
            OS.DelayMsec(80);
            ulong unscaledAfter = CombatClock.UnscaledNowMsec;
            ulong worldAfter = CombatClock.WorldNowMsec;
            float progressAfter = enemy.TelegraphProgress;
            pauseMenu.Close();

            if (unscaledAfter != unscaledBefore || worldAfter != worldBefore || !Mathf.IsEqualApprox(progressAfter, progressBefore))
            {
                failures.Add($"CombatClock did not freeze during pause: unscaled={unscaledBefore}->{unscaledAfter} world={worldBefore}->{worldAfter} telegraph={progressBefore:0.000}->{progressAfter:0.000}");
            }

            // 2. Engine.TimeScale = 0.35 -> OS.DelayMsec(100): WorldNow advances ~0.35x of UnscaledNow
            CombatClock.SetPaused(false);
            CombatClock.Sync();
            Engine.TimeScale = 0.35;
            ulong u0 = CombatClock.UnscaledNowMsec;
            ulong w0 = CombatClock.WorldNowMsec;
            OS.DelayMsec(100);
            ulong uDelta = CombatClock.UnscaledNowMsec - u0;
            ulong wDelta = CombatClock.WorldNowMsec - w0;
            if (uDelta < 80 || Math.Abs(wDelta - uDelta * 0.35) > 4.0)
                failures.Add($"CombatClock 0.35x scaling mismatch: uDelta={uDelta}ms wDelta={wDelta}ms");

            // 3. Player dodge horizontal displacement under 0.35x stays compensated to match 1.0x
            //    Note: inside synchronous _Ready(), MoveAndSlide() uses ambient GetProcessDeltaTime()
            //    which is not yet re-scaled by mid-frame Engine.TimeScale changes, whereas real physics
            //    ticks scale delta by Engine.TimeScale. Verify both invScale velocity feed (dx * TimeScale == normalDx)
            //    and post-step logical Velocity restoration (Velocity.X == DodgeSpeed).
            CombatClock.Sync();
            Engine.TimeScale = 1.0;
            (float normalDodgeDx, float normalEndVx) = MeasureSingleDodgeStep(player);

            CombatClock.Sync();
            Engine.TimeScale = 0.35;
            (float slowDodgeDx, float slowEndVx) = MeasureSingleDodgeStep(player);
            float compensatedRealTickDx = slowDodgeDx * (float)Engine.TimeScale;

            if (normalDodgeDx <= 1f ||
                Mathf.Abs(compensatedRealTickDx - normalDodgeDx) > normalDodgeDx * 0.05f ||
                !Mathf.IsEqualApprox(normalEndVx, player.DodgeSpeed) ||
                !Mathf.IsEqualApprox(slowEndVx, player.DodgeSpeed))
            {
                failures.Add($"player dodge compensation mismatch under time slow: normalDx={normalDodgeDx:0.00} rawSlowDx={slowDodgeDx:0.00} compensatedDx={compensatedRealTickDx:0.00} normalVx={normalEndVx:0.0} slowVx={slowEndVx:0.0}");
            }
        }
        finally
        {
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "dodge", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            CombatClock.Sync();
            Engine.TimeScale = 1.0;
            CombatClock.SetPaused(false);
            if (stage.GetParent() == host)
                host.RemoveChild(stage);
            stage.Free();
        }

        static (float Dx, float EndVx) MeasureSingleDodgeStep(PlayerController p)
        {
            p.ResetTo(new Vector2(400f, floorY - 23f));
            p._PhysicsProcess(0.05);
            float startX = p.GlobalPosition.X;
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "dodge", Pressed = true });
            Godot.Input.FlushBufferedEvents();
            p._Process(0.016);
            p._PhysicsProcess(0.016 * Engine.TimeScale);
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "dodge", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            return (p.GlobalPosition.X - startX, p.Velocity.X);
        }
    }
}
