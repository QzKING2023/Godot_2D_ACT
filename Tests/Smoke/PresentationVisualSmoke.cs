using System;
using Godot;
using ACTSpike.ACT.Arena;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Config;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;

namespace ACTSpike.ACT.Visual;

/// <summary>
/// Runtime smoke contract checks for Ticket #3 procedural visuals, telegraphs,
/// combat feedback, and time-slow visual field.
/// </summary>
public static partial class PresentationVisualSmoke
{
    public static void Check(
        SmokeTest host,
        PlayerController player,
        EnemyController enemy,
        TimeSlowManager timeSlow,
        Action<string> fail)
    {
        if (!CheckPlayerVisualMounted(player, fail))
            return;
        if (!CheckEnemyVisualMounted(enemy, fail))
            return;
        if (!CheckCombatFeedbackLayerMounted(host, out CombatFeedbackLayer? feedback, fail) || feedback is null)
            return;
        if (!CheckNullEnemyAttachContract(player, timeSlow, fail))
            return;
        if (!CheckFeedbackCueResponseContract(host, timeSlow, fail))
            return;
        if (!CheckPostureBreakCloseUpContract(host, fail))
            return;
        if (!CheckZeroAllocationGeometryContract(fail))
            return;
        if (!CheckIdleRedrawSuppressionContract(host, fail))
            return;

        var drawProbe = new ZeroAllocDrawProbeNode(fail)
        {
            Name = "PresentationZeroAllocDrawProbe"
        };
        host.AddChild(drawProbe);

        host.AddChild(new RuntimeVisualObserver(player, feedback, timeSlow, drawProbe, fail)
        {
            Name = "PresentationVisualRuntimeObserver"
        });
        GD.Print("[Smoke] PASS presentation visuals (PlayerVisual + EnemyVisual + CombatFeedbackLayer + null-enemy Attach + zero-alloc geometry + idle redraw suppression)");
    }

    private static bool CheckPlayerVisualMounted(PlayerController player, Action<string> fail)
    {
        foreach (Node child in player.GetChildren())
        {
            if (child is ColorRect)
            {
                fail($"legacy ColorRect '{child.Name}' still attached to Player");
                return false;
            }
        }

        if (player.Visual is null || player.GetNodeOrNull("Visual") is not PlayerVisual)
        {
            fail("PlayerVisual not mounted as Player/Visual");
            return false;
        }

        if (!player.Visual.IsTimeSlowBound)
        {
            fail("PlayerVisual is not bound to TimeSlowManager");
            return false;
        }

        return true;
    }

    private static bool CheckEnemyVisualMounted(EnemyController enemy, Action<string> fail)
    {
        foreach (Node child in enemy.GetChildren())
        {
            if (child is ColorRect or Label or Polygon2D or Line2D)
            {
                fail($"legacy placeholder node '{child.Name}' ({child.GetType().Name}) still attached to Enemy");
                return false;
            }
        }

        if (enemy.Visual is null || enemy.GetNodeOrNull("Visual") is not EnemyVisual)
        {
            fail("EnemyVisual not mounted as Enemy/Visual");
            return false;
        }

        if (enemy.GetNodeOrNull<Area2D>("Hurtbox") is null || enemy.GetNodeOrNull<CollisionShape2D>("BodyShape") is null)
        {
            fail("EnemyController missing expected BodyShape/Hurtbox child nodes");
            return false;
        }

        if (!enemy.Visual.IsPlayerBound || enemy.Visual.ZIndex != 1)
        {
            fail($"EnemyVisual binding/ZIndex invalid (bound={enemy.Visual.IsPlayerBound}, ZIndex={enemy.Visual.ZIndex})");
            return false;
        }

        return true;
    }

    private static bool CheckCombatFeedbackLayerMounted(
        SmokeTest host,
        out CombatFeedbackLayer? feedback,
        Action<string> fail)
    {
        Node? stage = host.GetParent();
        feedback = stage?.GetNodeOrNull<CombatFeedbackLayer>("CombatFeedbackLayer");
        if (feedback is null)
        {
            fail("CombatFeedbackLayer not mounted on stage");
            return false;
        }

        CanvasLayer? fieldLayer = feedback.GetNodeOrNull<CanvasLayer>("TimeSlowFieldLayer");
        if (fieldLayer is null || fieldLayer.Layer != 5)
        {
            fail($"TimeSlowFieldLayer missing or wrong Layer ({fieldLayer?.Layer.ToString() ?? "null"})");
            return false;
        }

        Control? overlay = fieldLayer.GetNodeOrNull<Control>("TimeSlowFieldOverlay");
        if (overlay is null || overlay.MouseFilter != Control.MouseFilterEnum.Ignore)
        {
            fail("TimeSlowFieldOverlay missing or MouseFilter != Ignore");
            return false;
        }

        return true;
    }

    private static bool CheckNullEnemyAttachContract(
        PlayerController player,
        TimeSlowManager timeSlow,
        Action<string> fail)
    {
        var detachedStage = new Node2D { Name = "DetachedStageProbe" };
        var detachedCamera = new Camera2D { Name = "DetachedCameraProbe" };
        detachedStage.AddChild(detachedCamera);

        try
        {
            CombatFeedbackLayer attached = CombatFeedbackLayer.Attach(
                detachedStage,
                player,
                enemy: null,
                timeSlow,
                detachedCamera);
            if (attached.TimeSlowFieldLayer.Layer != 5)
            {
                fail("CombatFeedbackLayer.Attach(enemy: null) did not configure TimeSlowFieldLayer(Layer=5)");
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            fail($"CombatFeedbackLayer.Attach(enemy: null) threw {ex.GetType().Name}: {ex.Message}");
            return false;
        }
        finally
        {
            detachedStage.Free();
        }
    }

    private static bool CheckFeedbackCueResponseContract(
        SmokeTest host,
        TimeSlowManager timeSlow,
        Action<string> fail)
    {
        var probeStage = new Node2D { Name = "FeedbackCueProbeStage" };
        var floor = new StaticBody2D { CollisionLayer = 2, CollisionMask = 0, Position = new Vector2(260f, 580f) };
        floor.AddChild(new CollisionShape2D { Shape = new RectangleShape2D { Size = new Vector2(400f, 40f) } });
        probeStage.AddChild(floor);

        var windows = new CombatWindowConfig
        {
            PerfectGuardSeconds = -0.1f,
            PerfectDodgeSeconds = 0.5f,
            HitstunSeconds = 0f,
            GuardDamagePerBlockedHit = 25f
        };
        var probePlayer = new PlayerController
        {
            Name = "CueProbePlayer",
            Position = new Vector2(260f, 537f),
            Windows = windows,
            TimeSlow = timeSlow.Config
        };
        var probeCam = new Camera2D { Name = "CueProbeCamera" };
        probePlayer.AddChild(probeCam);
        probeStage.AddChild(probePlayer);

        host.AddChild(probeStage);
        CombatFeedbackLayer probeFeedback = CombatFeedbackLayer.Attach(probeStage, probePlayer, null, timeSlow, probeCam);
        try
        {
            // Settle onto floor so block action is valid.
            probePlayer._PhysicsProcess(0.05);

            // 1. Normal Blocked (not guard broken): ring + particles + shake.
            int ringsBefore = probeFeedback.ActiveRingCount;
            int particlesBefore = probeFeedback.ActiveParticleCount;
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = true });
            Godot.Input.FlushBufferedEvents();
            probePlayer._Process(0.016);
            probePlayer._PhysicsProcess(0.016);
            probePlayer.TryReceiveEnemyAttack(15f, BossAttackKind.Normal, out AttackResolution blockRes);
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            probePlayer._PhysicsProcess(0.016);
            if (blockRes.Result != DefenseResult.Blocked ||
                probeFeedback.ActiveRingCount <= ringsBefore ||
                probeFeedback.ActiveParticleCount <= particlesBefore ||
                probeFeedback.ShakeIntensity < 4f)
            {
                fail($"Blocked feedback contract mismatch: result={blockRes.Result} rings={probeFeedback.ActiveRingCount - ringsBefore} " +
                     $"particles={probeFeedback.ActiveParticleCount - particlesBefore} shake={probeFeedback.ShakeIntensity:0.0}");
                return false;
            }

            // 2. GuardBroken (with GuardDamagePerBlockedHit = 120): ring + particles + shake >= 10f.
            windows.GuardDamagePerBlockedHit = 120f;
            ringsBefore = probeFeedback.ActiveRingCount;
            particlesBefore = probeFeedback.ActiveParticleCount;
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = true });
            Godot.Input.FlushBufferedEvents();
            probePlayer._Process(0.016);
            probePlayer._PhysicsProcess(0.016);
            probePlayer.TryReceiveEnemyAttack(15f, BossAttackKind.Normal, out AttackResolution guardBreakRes);
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            probePlayer._PhysicsProcess(0.016);
            if (guardBreakRes.Result != DefenseResult.Blocked ||
                probeFeedback.ActiveRingCount <= ringsBefore ||
                probeFeedback.ActiveParticleCount <= particlesBefore ||
                probeFeedback.ShakeIntensity < 10f)
            {
                fail($"GuardBroken feedback contract mismatch: result={guardBreakRes.Result} rings={probeFeedback.ActiveRingCount - ringsBefore} " +
                     $"particles={probeFeedback.ActiveParticleCount - particlesBefore} shake={probeFeedback.ShakeIntensity:0.0}");
                return false;
            }

            // 3. Hit: ring + particles + shake >= 10f.
            probePlayer.ResetTo(new Vector2(260f, 537f));
            probePlayer._PhysicsProcess(0.05);
            ringsBefore = probeFeedback.ActiveRingCount;
            particlesBefore = probeFeedback.ActiveParticleCount;
            probePlayer.TryReceiveEnemyAttack(15f, BossAttackKind.Normal, out AttackResolution hitRes);
            if (hitRes.Result != DefenseResult.Hit ||
                probeFeedback.ActiveRingCount <= ringsBefore ||
                probeFeedback.ActiveParticleCount <= particlesBefore ||
                probeFeedback.ShakeIntensity < 10f)
            {
                fail($"Hit feedback contract mismatch: result={hitRes.Result} rings={probeFeedback.ActiveRingCount - ringsBefore} " +
                     $"particles={probeFeedback.ActiveParticleCount - particlesBefore} shake={probeFeedback.ShakeIntensity:0.0}");
                return false;
            }

            // 4. PerfectBlocked: starburst flare + multi-ring + dense gold/white particle burst (replaces text banner).
            windows.PerfectGuardSeconds = 0.5f;
            probePlayer.ResetTo(new Vector2(260f, 537f));
            probePlayer._PhysicsProcess(0.05);
            ringsBefore = probeFeedback.ActiveRingCount;
            particlesBefore = probeFeedback.ActiveParticleCount;
            int flaresBefore = probeFeedback.ActiveFlareCount;
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = true });
            Godot.Input.FlushBufferedEvents();
            probePlayer._Process(0.016);
            probePlayer._PhysicsProcess(0.016);
            probePlayer.TryReceiveEnemyAttack(15f, BossAttackKind.Normal, out AttackResolution perfectBlockRes);
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            probePlayer._PhysicsProcess(0.016);
            if (perfectBlockRes.Result != DefenseResult.PerfectBlocked ||
                probeFeedback.ActiveFlareCount <= flaresBefore ||
                probeFeedback.ActiveRingCount - ringsBefore < 2 ||
                probeFeedback.ActiveParticleCount - particlesBefore < 30 ||
                probeFeedback.ShakeIntensity < 9f)
            {
                fail($"PerfectBlocked particle feedback mismatch: result={perfectBlockRes.Result} flares={probeFeedback.ActiveFlareCount - flaresBefore} " +
                     $"rings={probeFeedback.ActiveRingCount - ringsBefore} particles={probeFeedback.ActiveParticleCount - particlesBefore}");
                return false;
            }

            return true;
        }
        finally
        {
            Godot.Input.ParseInputEvent(new InputEventAction { Action = "block", Pressed = false });
            Godot.Input.FlushBufferedEvents();
            host.RemoveChild(probeStage);
            probeStage.Free();
        }
    }

    private static bool CheckPostureBreakCloseUpContract(SmokeTest host, Action<string> fail)
    {
        var probeStage = new Node2D { Name = "PostureCloseUpProbeStage" };
        var probeTime = new TimeSlowManager { Name = "CloseUpProbeTimeSlow", Config = new TimeSlowConfig() };
        var probeWindows = new CombatWindowConfig { BossSpawnSeconds = 0f, EnemyInitialDelaySeconds = 0f };
        var probePlayer = new PlayerController
        {
            Name = "CloseUpProbePlayer",
            Position = new Vector2(420f, 537f),
            Windows = probeWindows,
            TimeSlow = probeTime.Config
        };
        var probeBoss = new TowerAdjudicatorBoss
        {
            Name = "CloseUpProbeBoss",
            Position = new Vector2(1060f, 510f),
            Gravity = 0f
        };
        var probeCam = new Camera2D { Name = "CloseUpProbeCamera", Position = new Vector2(640f, 360f) };
        var probeRoster = new StageEnemyRoster { Name = "CloseUpProbeRoster" };

        probeStage.AddChild(probeTime);
        probeStage.AddChild(probePlayer);
        probeStage.AddChild(probeBoss);
        probeStage.AddChild(probeCam);
        probeStage.AddChild(probeRoster);
        host.AddChild(probeStage);

        CombatFeedbackLayer probeFeedback = CombatFeedbackLayer.AttachRoster(probeStage, probePlayer, probeRoster, probeTime, probeCam);
        try
        {
            probeBoss.Bind(probePlayer, probeWindows);
            probeRoster.Register(probeBoss);
            probeBoss._PhysicsProcess(0.016);

            // Break boss posture using rear directional skills so Blade Counter is bypassed
            Vector2 rear = probeBoss.GlobalPosition - new Vector2(probeBoss.Facing * 48f, 0f);
            for (int i = 0; i < 7 && !probeBoss.IsPostureBroken; i++)
            {
                probeBoss.TakeHit(new EnemyHitContext(1f, rear, new Vector2(probeBoss.Facing, 0f),
                    IsDirectionalSkill: true, CrossedTargetCenterline: true));
            }

            if (!probeBoss.IsPostureBroken ||
                !probeFeedback.IsPostureCloseUpActive ||
                !probeTime.IsCinematicSlowActive ||
                probeTime.Active ||
                !Mathf.IsEqualApprox(probeTime.Resource, probeTime.Config.MaxResource) ||
                Engine.TimeScale >= 0.5)
            {
                fail($"posture close-up trigger mismatch: broken={probeBoss.IsPostureBroken} closeUp={probeFeedback.IsPostureCloseUpActive} " +
                     $"cinSlow={probeTime.IsCinematicSlowActive} qActive={probeTime.Active} scale={Engine.TimeScale:0.00}");
                return false;
            }

            // Advance into peak hold on first _Process step
            probeFeedback._Process(0.16);
            if (probeFeedback.PostureCloseUpBlend < 0.9f ||
                probeCam.Zoom.X < 1.35f ||
                probeCam.Offset.X <= 0f)
            {
                fail($"posture close-up camera zoom/pan mismatch: blend={probeFeedback.PostureCloseUpBlend:0.00} zoom={probeCam.Zoom.X:0.00} offset={probeCam.Offset}");
                return false;
            }

            return true;
        }
        finally
        {
            host.RemoveChild(probeStage);
            probeStage.Free();
            if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1.0f))
                fail($"posture close-up teardown leaked Engine.TimeScale={Engine.TimeScale:0.000}");
        }
    }

    private static readonly Vector2[] ProbePolygonPoints =
    {
        new(-12f, -18f), new(0f, -28f), new(14f, -14f), new(10f, 16f), new(-8f, 18f)
    };

    private static bool CheckZeroAllocationGeometryContract(Action<string> fail)
    {
        var rect = new Rect2(10f, 20f, 120f, 24f);
        var center = new Vector2(64f, 64f);

        // Warmup thread-static vertex buffers before measuring managed heap allocations.
        _ = GeometricDraw.BuildDiamondPooled(center, 8f, 12f);
        _ = GeometricDraw.BuildSkewedRectPooled(rect, 8f);
        Vector2[] sample = GeometricDraw.TransformPointsPooled(ProbePolygonPoints, center, 1.2f, 0.9f, 0.35f);
        if (sample.Length != ProbePolygonPoints.Length)
        {
            fail($"TransformPointsPooled length mismatch: expected {ProbePolygonPoints.Length}, got {sample.Length}");
            return false;
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            Vector2[] d = GeometricDraw.BuildDiamondPooled(center, 8f, 12f);
            Vector2[] s = GeometricDraw.BuildSkewedRectPooled(rect, 8f);
            Vector2[] p = GeometricDraw.TransformPointsPooled(ProbePolygonPoints, center, 1.2f, 0.9f, 0.35f);
            if (d.Length != 4 || s.Length != 4 || p.Length != ProbePolygonPoints.Length)
            {
                fail("pooled geometry buffer returned unexpected vertex count");
                return false;
            }
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        if (allocated > 0)
        {
            fail($"geometry helper hot path allocated {allocated} managed bytes across 100 iterations (expected 0)");
            return false;
        }

        return true;
    }

    private static bool CheckIdleRedrawSuppressionContract(SmokeTest host, Action<string> fail)
    {
        var probeStage = new Node2D { Name = "IdleRedrawProbeStage" };
        var probeTime = new TimeSlowManager { Name = "IdleProbeTimeSlow", Config = new TimeSlowConfig() };
        var probeWindows = new CombatWindowConfig { PerfectGuardSeconds = -0.1f, HitstunSeconds = 0f };
        var probePlayer = new PlayerController
        {
            Name = "IdleProbePlayer",
            Position = new Vector2(260f, 537f),
            Windows = probeWindows,
            TimeSlow = probeTime.Config
        };
        var probeCam = new Camera2D { Name = "IdleProbeCamera" };
        var probeHud = new CombatHud
        {
            Name = "IdleProbeHud",
            Player = probePlayer,
            TimeSlow = probeTime,
            ArenaMessage = "初始目标"
        };

        probeStage.AddChild(probeTime);
        probeStage.AddChild(probePlayer);
        probeStage.AddChild(probeCam);
        probeStage.AddChild(probeHud);
        host.AddChild(probeStage);

        CombatFeedbackLayer probeFeedback = CombatFeedbackLayer.Attach(probeStage, probePlayer, null, probeTime, probeCam);
        try
        {
            // Initial frame establishes HUD snapshot and settles overlay.
            probeFeedback.StepFeedbackForSmoke(0.016f);
            probeHud._Process(0.016);

            int fbBaseline = probeFeedback.RedrawQueuedCount;
            int overlayBaseline = probeFeedback.OverlayRedrawQueuedCount;
            int hudBaseline = probeHud.RedrawQueuedCount;

            for (int i = 0; i < 10; i++)
            {
                probeFeedback.StepFeedbackForSmoke(0.016f);
                probeHud._Process(0.016);
            }

            if (probeFeedback.RedrawQueuedCount != fbBaseline ||
                probeFeedback.OverlayRedrawQueuedCount != overlayBaseline ||
                probeHud.RedrawQueuedCount != hudBaseline)
            {
                fail($"idle redraw suppression failed: fb={probeFeedback.RedrawQueuedCount - fbBaseline}, " +
                     $"overlay={probeFeedback.OverlayRedrawQueuedCount - overlayBaseline}, hud={probeHud.RedrawQueuedCount - hudBaseline}");
                return false;
            }

            probeHud.ArenaMessage = "更新目标";
            probeHud._Process(0.016);
            if (probeHud.RedrawQueuedCount != hudBaseline + 1)
            {
                fail($"CombatHud did not redraw on dirty state change (expected {hudBaseline + 1}, got {probeHud.RedrawQueuedCount})");
                return false;
            }
            probeHud._Process(0.016);
            if (probeHud.RedrawQueuedCount != hudBaseline + 1)
            {
                fail($"CombatHud kept redrawing after state stabilized (expected {hudBaseline + 1}, got {probeHud.RedrawQueuedCount})");
                return false;
            }

            // Spawn active particles via hit, verify active redraw, then settle back to zero redraws.
            probePlayer.TryReceiveEnemyAttack(10f, BossAttackKind.Normal, out _);
            probeFeedback.StepFeedbackForSmoke(0.016f);
            if (probeFeedback.RedrawQueuedCount <= fbBaseline)
            {
                fail("CombatFeedbackLayer did not redraw when particles/rings became active");
                return false;
            }

            for (int i = 0; i < 40 && (probeFeedback.ActiveParticleCount > 0 || probeFeedback.ActiveRingCount > 0 || probeFeedback.ActiveFlareCount > 0); i++)
                probeFeedback.StepFeedbackForSmoke(0.05f);
            if (probeFeedback.ActiveParticleCount > 0 || probeFeedback.ActiveRingCount > 0 || probeFeedback.ActiveFlareCount > 0)
            {
                fail("CombatFeedbackLayer effects did not expire within smoke budget");
                return false;
            }

            int settledFb = probeFeedback.RedrawQueuedCount;
            for (int i = 0; i < 5; i++)
                probeFeedback.StepFeedbackForSmoke(0.016f);
            if (probeFeedback.RedrawQueuedCount != settledFb)
            {
                fail($"CombatFeedbackLayer kept redrawing after effects cleared ({settledFb} -> {probeFeedback.RedrawQueuedCount})");
                return false;
            }

            return true;
        }
        finally
        {
            host.RemoveChild(probeStage);
            probeStage.Free();
        }
    }

    private sealed partial class ZeroAllocDrawProbeNode : Node2D
    {
        private readonly Action<string> _fail;
        public bool DrawExecuted { get; private set; }

        public ZeroAllocDrawProbeNode(Action<string> fail)
        {
            _fail = fail;
        }

        public override void _Draw()
        {
            var rect = new Rect2(10f, 20f, 120f, 24f);
            var center = new Vector2(64f, 64f);
            Color fill = RuinGeometryPalette.PlayerBlade;
            Color bg = RuinGeometryPalette.HudPanelDark;
            Color edge = RuinGeometryPalette.PlatformTopLit;

            // Warmup once inside real CanvasItem._Draw() pass.
            GeometricDraw.Diamond(this, center, 6f, 8f, fill);
            GeometricDraw.SkewedRect(this, rect, 8f, bg);
            GeometricDraw.SkewedRect(this, rect, 8f, bg, edge, 1.5f);
            GeometricDraw.AngledBar(this, rect, 0.75f, bg, fill, 8f);
            GeometricDraw.FillTransformedPolygon(this, ProbePolygonPoints, fill, center, 1f, 1f, 0.25f);
            GeometricDraw.StrokeSkewedRect(this, rect, 8f, edge, 1.2f);

            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++)
            {
                GeometricDraw.Diamond(this, center, 6f, 8f, fill);
                GeometricDraw.SkewedRect(this, rect, 8f, bg);
                GeometricDraw.AngledBar(this, rect, 0.75f, bg, fill, 8f);
                GeometricDraw.FillTransformedPolygon(this, ProbePolygonPoints, fill, center, 1f, 1f, 0.25f);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            DrawExecuted = true;
            if (allocated > 0)
                _fail($"CanvasItem._Draw geometric hot path allocated {allocated} managed bytes across 100 iterations");
        }
    }

    private sealed partial class RuntimeVisualObserver : Node
    {
        private readonly PlayerController _player;
        private readonly CombatFeedbackLayer _feedback;
        private readonly TimeSlowManager _timeSlow;
        private readonly ZeroAllocDrawProbeNode _drawProbe;
        private readonly Action<string> _fail;

        private bool _sawParticles;
        private bool _sawRings;
        private bool _sawAttackLandedRing;
        private bool _sawPerfectBlockVfx;
        private bool _sawPerfectDodgeShake;
        private bool _sawHitRing;
        private bool _sawAfterimages;
        private float _peakTimeSlowBlend;
        private bool _sawTimeSlowFieldFade;
        private bool _timeScaleCorrupted;
        private bool _hitstopActiveInSmoke;
        private bool _verified;

        public RuntimeVisualObserver(
            PlayerController player,
            CombatFeedbackLayer feedback,
            TimeSlowManager timeSlow,
            ZeroAllocDrawProbeNode drawProbe,
            Action<string> fail)
        {
            _player = player;
            _feedback = feedback;
            _timeSlow = timeSlow;
            _drawProbe = drawProbe;
            _fail = fail;
        }

        public override void _Ready()
        {
            _player.AttackLanded += OnAttackLanded;
            _player.DefenseResolved += OnDefenseResolved;
        }

        public override void _Process(double delta)
        {
            if (_feedback.ActiveParticleCount > 0) _sawParticles = true;
            if (_feedback.ActiveRingCount > 0) _sawRings = true;
            if (_player.Visual.AfterimageCount > 0) _sawAfterimages = true;

            if (_timeSlow.Active)
            {
                _peakTimeSlowBlend = Mathf.Max(_peakTimeSlowBlend, _feedback.TimeSlowBlend);
            }
            else
            {
                if (!Mathf.IsEqualApprox((float)Engine.TimeScale, 1f))
                    _timeScaleCorrupted = true;
                if (_peakTimeSlowBlend > 0.05f && _feedback.TimeSlowBlend < _peakTimeSlowBlend)
                    _sawTimeSlowFieldFade = true;
            }

            if (_feedback.IsHitstopActive)
                _hitstopActiveInSmoke = true;
        }

        public override void _ExitTree()
        {
            if (GodotObject.IsInstanceValid(_player))
            {
                _player.AttackLanded -= OnAttackLanded;
                _player.DefenseResolved -= OnDefenseResolved;
            }
        }

        private void OnAttackLanded(PlayerHitCue _)
        {
            if (_feedback.ActiveRingCount > 0 && _feedback.ActiveParticleCount > 0 && _feedback.ShakeIntensity > 0f)
                _sawAttackLandedRing = true;
        }

        private void OnDefenseResolved(PlayerDefenseCue cue)
        {
            if (cue.Result == DefenseResult.PerfectBlocked &&
                _feedback.ActiveFlareCount > 0 &&
                _feedback.ActiveRingCount >= 2 &&
                _feedback.ActiveParticleCount >= 30 &&
                _feedback.ShakeIntensity >= 9f)
            {
                _sawPerfectBlockVfx = true;
            }

            if (cue.Result == DefenseResult.PerfectDodged &&
                _feedback.ActiveFlareCount > 0 &&
                _feedback.ActiveRingCount >= 3 &&
                _feedback.ActiveParticleCount >= 30 &&
                _feedback.ShakeIntensity >= 6f)
            {
                _sawPerfectDodgeShake = true;
            }

            if (cue.Result == DefenseResult.Hit &&
                _feedback.ActiveRingCount > 0 &&
                _feedback.ActiveParticleCount > 0 &&
                _feedback.ShakeIntensity >= 10f)
            {
                _sawHitRing = true;
            }

            if (!cue.IsDown || _verified) return;
            _verified = true;

            bool ok = _sawParticles && _sawRings && _sawAttackLandedRing &&
                      _sawPerfectBlockVfx && _sawPerfectDodgeShake && _sawHitRing && _sawAfterimages &&
                      _peakTimeSlowBlend > 0.05f && _sawTimeSlowFieldFade &&
                      !_timeScaleCorrupted && !_hitstopActiveInSmoke;

            if (ok)
            {
                GD.Print($"[Smoke] PASS presentation runtime VFX (particles, flares, rings, shake, afterimages, TimeSlowField fade, TimeScale isolation, drawAllocProbeExecuted={_drawProbe.DrawExecuted})");
            }
            else
            {
                _fail($"runtime VFX mismatch: particles={_sawParticles} rings={_sawRings} atkRing={_sawAttackLandedRing} " +
                      $"pBlockVfx={_sawPerfectBlockVfx} pDodgeShake={_sawPerfectDodgeShake} hitRing={_sawHitRing} afterimages={_sawAfterimages} " +
                      $"slowPeak={_peakTimeSlowBlend:0.00} slowFade={_sawTimeSlowFieldFade} " +
                      $"timeScaleCorrupted={_timeScaleCorrupted} hitstopInSmoke={_hitstopActiveInSmoke}");
            }
        }
    }
}
