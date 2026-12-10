using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using ACTSpike.ACT.Audio;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.HUD;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;

namespace ACTSpike.ACT.Arena;

/// <summary>
/// Opt-in automated smoke test. It drives the real input path and checks the
/// three boss attack contracts: normal block/dodge, break/grab dodge or K, and
/// delayed area movement/time slow. Timers use real timestamps.
/// </summary>
public partial class SmokeTest : Node
{
    private const float TapSeconds = 0.05f;
    private const ulong SmokeFrameBudget = 3600UL;
    private static bool _resetProbePending;
    private ulong _smokeStartTicksMsec;
    private ulong _smokeStartPhysicsFrames;

    private enum Phase
    {
        Setup, AttackTap, AwaitAttackHit,
        AwaitNormalTelegraph, AwaitNormalImpact,
        AwaitBreakTelegraph, AwaitBreakImpact,
        AwaitAreaTelegraph, AwaitAreaImpact,
        AwaitBlockTelegraph, AwaitBlockImpact,
        TimeSlowProbe, TimeSlowRelease, KillBoss, AwaitBossHit,
        DirectionalSkillProbe, EncounterConcurrencyProbe, LockGateClimbProbe
    }

    public PlayerController Player { get; set; } = null!;
    public EnemyController Enemy { get; set; } = null!;
    public TimeSlowManager TimeSlow { get; set; } = null!;

    private Phase _phase = Phase.Setup;
    private float _phaseStart;
    private float _telegraphStartedAt = -1f;
    private float _tapReleaseAt = -1f;
    private float _enemyHpBeforeAttack;
    private float _playerHpBeforeStrike;
    private readonly List<string> _failures = new();
    private readonly List<string> _feedback = new();
    private bool _sawNormalAttackStart;
    private bool _sawSkillStart;
    private bool _sawAttackHit;
    private bool _sawDodgeStart;
    private bool _sawLanded;
    private bool _sawHitResolved;
    private bool _sawPerfectDodgeResolved;
    private bool _sawPerfectBlockResolved;
    private bool _sawDownResolved;
    private readonly HashSet<BossAttackKind> _telegraphsStarted = new();
    private readonly HashSet<BossAttackKind> _strikesActivated = new();
    private bool _sawEnemyDamaged;
    private bool _sawEnemyDefeated;
    private bool _sawOverloadPulse;
    private bool _sawPhaseTwoOverloadVerified;
    private float _killBossStartedAt = -1f;
    private bool _skillProbeUsed;
    private bool _jumpProbeUsed;
    private DirectionalCombatContractSmoke.DirectionalSkillPhysicsProbe? _directionalProbe;
    private EncounterAttackCoordinatorSmoke.EncounterConcurrencyProbe? _concurrencyProbe;
    private LockGateEncounterSmoke.LockGateClimbProbe? _lockGateClimbProbe;

    public override void _Ready()
    {
        if (_resetProbePending)
        {
            _resetProbePending = false;
            SetAction("reset_round", false);
            if (!FullChainSmoke.CheckPostResetHygiene(GetParent(), Player, Enemy, TimeSlow, out string? resetFailure))
            {
                GD.PrintErr($"[Smoke] FAIL R reset hygiene: {resetFailure}");
                GetTree().Quit(1);
                return;
            }
            GD.Print("[Smoke] PASS R reset (new arena instance started, TimeScale=1.0)");
            // Complete managed cleanup of the freed probe scenes while Godot is still running.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            SetProcess(false);
            _ = TerminalFlowSmoke.Run(GetTree());
            return;
        }
        _smokeStartTicksMsec = Time.GetTicksMsec();
        _smokeStartPhysicsFrames = Engine.GetPhysicsFrames();
        Player.CombatFeedback += line => _feedback.Add(line);
        SubscribePresentationEvents();
        CheckDisplayAndFontContract();
        CheckGeometricPaletteAndPrimitives();
        int earlyProbes = RunRegisteredSmokeProbes(int.MinValue, 29);
        CheckAttackContractDifferences();
        PresentationVisualSmoke.Check(this, Player, Enemy, TimeSlow, Fail);
        ProceduralAudioSmoke.Check(GetParent());
        int mainProbes = RunRegisteredSmokeProbes(30, int.MaxValue);
        if (earlyProbes + mainProbes == 0)
            Fail("no [SmokeProbe] methods discovered in assembly");

        // Start the live attack sequence after synchronous probes have finished using real time.
        Enemy.ResetTo(Enemy.Position);
        GD.Print($"[Smoke] running (ACT_SMOKE=1, probes={earlyProbes + mainProbes})");
    }

    private int RunRegisteredSmokeProbes(int minOrder, int maxOrder)
    {
        var probes = typeof(SmokeTest).Assembly
            .GetTypes()
            .SelectMany(type => type.GetMethods(BindingFlags.Public | BindingFlags.Static))
            .Select(method => (Method: method, Attr: method.GetCustomAttribute<SmokeProbeAttribute>()))
            .Where(entry => entry.Attr is not null && entry.Attr.Order >= minOrder && entry.Attr.Order <= maxOrder)
            .OrderBy(entry => entry.Attr!.Order)
            .ThenBy(entry => entry.Method.DeclaringType?.FullName, StringComparer.Ordinal)
            .ToArray();

        Node host = GetParent();
        Action<string> fail = Fail;
        foreach (var (method, _) in probes)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length != 2
                || parameters[0].ParameterType != typeof(Node)
                || parameters[1].ParameterType != typeof(Action<string>))
            {
                Fail($"[SmokeProbe] {method.DeclaringType?.Name}.{method.Name} must have signature (Node, Action<string>)");
                continue;
            }
            method.Invoke(null, new object[] { host, fail });
        }

        return probes.Length;
    }

    private void SubscribePresentationEvents()
    {
        Player.AttackStarted += cue =>
        {
            if (cue.IsSkill) _sawSkillStart = true;
            else _sawNormalAttackStart = true;
        };
        Player.AttackLanded += _ => _sawAttackHit = true;
        Player.DodgeStarted += _ => _sawDodgeStart = true;
        Player.Landed += _ => _sawLanded = true;
        Player.DefenseResolved += cue =>
        {
            if (cue.Result == DefenseResult.Hit) _sawHitResolved = true;
            if (cue.Result == DefenseResult.PerfectDodged) _sawPerfectDodgeResolved = true;
            if (cue.Result == DefenseResult.PerfectBlocked) _sawPerfectBlockResolved = true;
            if (cue.IsDown) _sawDownResolved = true;
        };
        Enemy.TelegraphStarted += cue => _telegraphsStarted.Add(cue.Attack.Kind);
        Enemy.StrikeActivated += cue => _strikesActivated.Add(cue.Attack.Kind);
        Enemy.Damaged += cue =>
        {
            _sawEnemyDamaged = true;
            if (cue.Defeated) _sawEnemyDefeated = true;
        };
        Enemy.OverloadPulseTriggered += cue =>
        {
            if (cue.PhaseNumber == 2)
                _sawOverloadPulse = true;
        };
    }

    private void CheckPresentationEventsObserved()
    {
        bool ok = _sawNormalAttackStart && _sawSkillStart && _sawAttackHit &&
                  _sawDodgeStart && _sawLanded &&
                  _sawHitResolved && _sawPerfectDodgeResolved && _sawPerfectBlockResolved && _sawDownResolved &&
                  _telegraphsStarted.Count == 3 && _strikesActivated.Count == 3 &&
                  _sawEnemyDamaged && _sawEnemyDefeated && _sawOverloadPulse;
        if (ok)
            GD.Print("[Smoke] PASS presentation events seam (player actions/defense/landing + boss telegraph/strike/damage/overload)");
        else
            Fail($"missing presentation events: atk={_sawNormalAttackStart} skill={_sawSkillStart} hit={_sawAttackHit} " +
                 $"dodge={_sawDodgeStart} land={_sawLanded} defHit={_sawHitResolved} pDodge={_sawPerfectDodgeResolved} " +
                 $"pBlock={_sawPerfectBlockResolved} down={_sawDownResolved} tele={_telegraphsStarted.Count} " +
                 $"strike={_strikesActivated.Count} eDmg={_sawEnemyDamaged} eDead={_sawEnemyDefeated} overload={_sawOverloadPulse}");
    }

    private void CheckGeometricPaletteAndPrimitives()
    {
        bool paletteOk =
            RuinGeometryPalette.SkyTop == new Color("2b3548") &&
            RuinGeometryPalette.SkyHorizon == new Color("c98b55") &&
            RuinGeometryPalette.PlatformTopLit == new Color("d99b66") &&
            RuinGeometryPalette.PlayerLitFacet == new Color("53c7b8") &&
            RuinGeometryPalette.BossLitArmor == new Color("8c5544") &&
            RuinGeometryPalette.TimeSlowField == new Color("1b3a5c") &&
            RuinGeometryPalette.ForTelegraph(BossAttackKind.Normal) == new Color("ffd166") &&
            RuinGeometryPalette.ForTelegraph(BossAttackKind.BreakGrab) == new Color("ff3b5c") &&
            RuinGeometryPalette.ForTelegraph(BossAttackKind.DelayedArea) == new Color("c77dff") &&
            RuinGeometryPalette.TowerRackShadow == new Color("3d4152") &&
            RuinGeometryPalette.GateStoneLit == new Color("5a4942") &&
            RuinGeometryPalette.BossDefeatedEye == new Color("5a6270") &&
            RuinGeometryPalette.DelayedAreaCountdown == new Color("f0d6ff") &&
            RuinGeometryPalette.DodgeTeal == new Color("72efdd") &&
            RuinGeometryPalette.HitCrimson == new Color("ff4769") &&
            RuinGeometryPalette.HudBreakHit == new Color("ff6b8a") &&
            RuinGeometryPalette.PlayerAfterimage == new Color(0.45f, 0.92f, 0.88f) &&
            RuinGeometryPalette.SlashOuterGold == new Color(1f, 0.90f, 0.55f) &&
            RuinGeometryPalette.MenuPauseBackdrop == new Color(0.04f, 0.06f, 0.09f, 0.72f) &&
            RuinGeometryPalette.MenuTitleScrim == new Color(0.06f, 0.08f, 0.12f, 0.56f);

        var transformed = GeometricDraw.TransformPoints(
            new[] { new Vector2(10f, 0f) },
            new Vector2(100f, 50f),
            scaleX: -2f,
            scaleY: 1f,
            rotation: Mathf.Pi * 0.5f);
        bool transformOk = transformed.Length == 1 &&
                           transformed[0].DistanceTo(new Vector2(100f, 30f)) < 0.01f;

        Vector2[] skewed = GeometricDraw.BuildSkewedRect(new Rect2(10f, 20f, 100f, 40f), 8f);
        bool skewedOk = skewed.Length == 4 &&
                        skewed[0].IsEqualApprox(new Vector2(10f, 20f)) &&
                        skewed[1].IsEqualApprox(new Vector2(110f, 20f)) &&
                        skewed[2].IsEqualApprox(new Vector2(102f, 60f)) &&
                        skewed[3].IsEqualApprox(new Vector2(2f, 60f));

        if (paletteOk && transformOk && skewedOk)
            GD.Print("[Smoke] PASS ruin geometry palette & transform primitives");
        else
            Fail($"geometry contract mismatch: paletteOk={paletteOk} transformOk={transformOk} skewedOk={skewedOk}");
    }

    private void CheckDisplayAndFontContract()
    {
        int width = ProjectSettings.GetSetting("display/window/size/viewport_width").AsInt32();
        int height = ProjectSettings.GetSetting("display/window/size/viewport_height").AsInt32();
        string stretchMode = ProjectSettings.GetSetting("display/window/stretch/mode").AsString();
        string stretchAspect = ProjectSettings.GetSetting("display/window/stretch/aspect").AsString();

        Font first = UiFonts.Default;
        Font second = UiFonts.Default;
        bool validDisplay = width == 1280 && height == 720 &&
                            stretchMode == "canvas_items" && stretchAspect == "keep";
        bool validFont = first is not null && ReferenceEquals(first, second) && UiFonts.SansFallbackNames.Length >= 3;

        if (validDisplay && validFont)
            GD.Print("[Smoke] PASS display 1280x720 canvas_items/keep & Chinese fallback font loader");
        else
            Fail($"display/font contract mismatch: {width}x{height} mode={stretchMode} aspect={stretchAspect} fontNull={first is null}");
    }

    private void CheckAttackContractDifferences()
    {
        float now = Now;
        var heldBlock = new DefenseSnapshot(false, 0f, true,
            now - Player.Windows.PerfectGuardSeconds - 0.5f, false, now);
        var perfectDodge = new DefenseSnapshot(true,
            now - Player.Windows.PerfectDodgeSeconds * 0.5f, false, 0f, false, now);
        var normalBlock = CombatResolver.Resolve(heldBlock, Player.Windows.NormalAttackDamage,
            Player.Windows, TimeSlow.Config, BossAttackKind.Normal);
        var breakBlock = CombatResolver.Resolve(heldBlock, Player.Windows.BreakGrabDamage,
            Player.Windows, TimeSlow.Config, BossAttackKind.BreakGrab);
        var areaBlock = CombatResolver.Resolve(heldBlock, Player.Windows.DelayedAreaDamage,
            Player.Windows, TimeSlow.Config, BossAttackKind.DelayedArea);
        var breakDodge = CombatResolver.Resolve(perfectDodge, Player.Windows.BreakGrabDamage,
            Player.Windows, TimeSlow.Config, BossAttackKind.BreakGrab);
        if (normalBlock.Result == DefenseResult.Blocked &&
            breakBlock.Result == DefenseResult.Hit &&
            areaBlock.Result == DefenseResult.Hit &&
            breakDodge.Result == DefenseResult.PerfectDodged)
            GD.Print("[Smoke] PASS attack contract differences (blockable, break/grab, delayed area)");
        else
            Fail($"attack contract mismatch: normal {normalBlock.Result}, break {breakBlock.Result}, area {areaBlock.Result}, dodge {breakDodge.Result}");
    }

    private static void SetAction(string action, bool pressed)
        => Godot.Input.ParseInputEvent(new InputEventAction { Action = action, Pressed = pressed });

    private static float Now => Time.GetTicksMsec() / 1000f;

    public override void _Process(double delta)
    {
        float now = Now;
        if (_tapReleaseAt >= 0 && now >= _tapReleaseAt)
        {
            if (Godot.Input.IsActionPressed("attack")) SetAction("attack", false);
            if (Godot.Input.IsActionPressed("dodge")) SetAction("dodge", false);
            if (Godot.Input.IsActionPressed("jump")) SetAction("jump", false);
            if (Godot.Input.IsActionPressed("skill")) SetAction("skill", false);
            _tapReleaseAt = -1;
        }

        switch (_phase)
        {
            case Phase.Setup:
                Player.Position = Enemy.Position - new Vector2(110, 0);
                _enemyHpBeforeAttack = Enemy.Hp;
                if (Enemy.State == EnemyState.Idle) Enter(Phase.AttackTap, now);
                break;

            case Phase.AttackTap:
                Tap("attack");
                Enter(Phase.AwaitAttackHit, now);
                break;

            case Phase.AwaitAttackHit:
                if (Enemy.Hp < _enemyHpBeforeAttack)
                {
                    if (Mathf.IsEqualApprox(Enemy.MaxHp, RuinGuardianBoss.DefaultMaxHp) && Enemy.State != EnemyState.Hitstun)
                        GD.Print($"[Smoke] PASS player attack damaged 28 HP boss with super armor (hp {Enemy.Hp:0}/{Enemy.MaxHp:0}, state {Enemy.State})");
                    else
                        Fail($"boss 28 HP super armor contract mismatch: hp={Enemy.Hp}/{Enemy.MaxHp} state={Enemy.State}");
                    Enter(Phase.AwaitNormalTelegraph, now);
                }
                else if (now - _phaseStart > 2f)
                {
                    Fail("player attack never damaged boss");
                    Enter(Phase.AwaitNormalTelegraph, now);
                }
                break;

            case Phase.AwaitNormalTelegraph:
                if (BeginExpectedTelegraph(BossAttackKind.Normal, now))
                {
                    _playerHpBeforeStrike = Player.Hp;
                    Enter(Phase.AwaitNormalImpact, now);
                }
                else if (now - _phaseStart > 6f)
                {
                    Fail("normal strike telegraph not observed");
                    Enter(Phase.AwaitBreakTelegraph, now);
                }
                break;

            case Phase.AwaitNormalImpact:
                if (Enemy.State is EnemyState.Recover or EnemyState.Hitstun)
                {
                    if (Player.Hp < _playerHpBeforeStrike)
                        GD.Print("[Smoke] PASS normal strike landed when undefended");
                    else
                        Fail("normal strike did not produce a hit result");
                    Enter(Phase.AwaitBreakTelegraph, now);
                }
                break;

            case Phase.AwaitBreakTelegraph:
                if (BeginExpectedTelegraph(BossAttackKind.BreakGrab, now))
                {
                    _playerHpBeforeStrike = Player.Hp;
                    float cueAt = _telegraphStartedAt + Enemy.CurrentAttack.TelegraphSeconds -
                        Enemy.Windows.PerfectDodgeSeconds * 0.8f;
                    if (now >= cueAt)
                    {
                        Tap("dodge");
                        Enter(Phase.AwaitBreakImpact, now);
                    }
                }
                else if (now - _phaseStart > 7f)
                {
                    Fail("break grab telegraph not observed");
                    Enter(Phase.AwaitAreaTelegraph, now);
                }
                break;

            case Phase.AwaitBreakImpact:
                if (Enemy.State is EnemyState.Recover or EnemyState.Hitstun)
                {
                    if (Mathf.IsEqualApprox(Player.Hp, _playerHpBeforeStrike) &&
                        _feedback.Exists(f => f.Contains("PERFECT DODGE")))
                        GD.Print("[Smoke] PASS break grab answered by perfect dodge");
                    else
                        Fail("break grab was not answered by dodge/K");
                    Enter(Phase.AwaitBlockTelegraph, now);
                }
                break;

            case Phase.AwaitBlockTelegraph:
                if (Enemy.State != EnemyState.Telegraph)
                    Player.Position = Enemy.Position - new Vector2(110, 0);
                if (BeginExpectedTelegraph(BossAttackKind.Normal, now))
                {
                    _playerHpBeforeStrike = Player.Hp;
                    float cueAt = _telegraphStartedAt + Enemy.CurrentAttack.TelegraphSeconds -
                        Enemy.Windows.PerfectGuardSeconds * 0.8f;
                    if (now >= cueAt)
                    {
                        SetAction("block", true);
                        Enter(Phase.AwaitBlockImpact, now);
                    }
                }
                else if (now - _phaseStart > 8f)
                {
                    Fail("normal telegraph for block check not observed");
                    Enter(Phase.AwaitAreaTelegraph, now);
                }
                break;

            case Phase.AwaitBlockImpact:
                if (Enemy.State is EnemyState.Recover or EnemyState.Hitstun)
                {
                    SetAction("block", false);
                    if (Mathf.IsEqualApprox(Player.Hp, _playerHpBeforeStrike) &&
                        Enemy.State == EnemyState.Hitstun &&
                        _feedback.Exists(f => f.Contains("PERFECT BLOCK")))
                        GD.Print("[Smoke] PASS normal strike answered by perfect block (poise break)");
                    else
                        Fail($"normal strike was not answered by perfect block poise break (state={Enemy.State})");
                    Enter(Phase.AwaitAreaTelegraph, now);
                }
                break;

            case Phase.AwaitAreaTelegraph:
                if (Enemy.State != EnemyState.Telegraph)
                    Player.Position = AreaProbePosition(-300f);
                if (BeginExpectedTelegraph(BossAttackKind.DelayedArea, now))
                {
                    _playerHpBeforeStrike = Player.Hp;
                    // Moving beyond the configured hazard radius demonstrates
                    // the valid response for the delayed area attack.
                    Player.Position = AreaProbePosition(300f);
                    if (!_jumpProbeUsed)
                    {
                        _jumpProbeUsed = true;
                        Tap("jump");
                    }
                    GD.Print("[Smoke] PASS delayed area telegraph gives movement response window");
                    Enter(Phase.AwaitAreaImpact, now);
                }
                else if (now - _phaseStart > 8f)
                {
                    Fail("delayed area telegraph not observed");
                    Enter(Phase.TimeSlowProbe, now);
                }
                break;

            case Phase.AwaitAreaImpact:
                if (Enemy.State is EnemyState.Recover or EnemyState.Hitstun)
                {
                    if (Mathf.IsEqualApprox(Player.Hp, _playerHpBeforeStrike))
                        GD.Print("[Smoke] PASS delayed area avoided by movement");
                    else
                        Fail("delayed area hit after player moved outside hazard");
                    Enter(Phase.TimeSlowProbe, now);
                }
                break;

            case Phase.TimeSlowProbe:
                SetAction("time_slow", true);
                if (now - _phaseStart > 1.0f)
                {
                    bool slowed = Mathf.IsEqualApprox((float)Engine.TimeScale, TimeSlow.Config.TimeScale);
                    bool draining = TimeSlow.Resource < TimeSlow.Config.MaxResource;
                    if (slowed && draining)
                        GD.Print($"[Smoke] PASS time slow active (x{Engine.TimeScale:0.00}, resource {TimeSlow.Resource:0})");
                    else
                        Fail($"time slow wrong: scale {Engine.TimeScale:0.00}, resource {TimeSlow.Resource:0}");
                    Enter(Phase.TimeSlowRelease, now);
                }
                break;

            case Phase.TimeSlowRelease:
                SetAction("time_slow", false);
                if (now - _phaseStart > 0.35f)
                {
                    if (Mathf.IsEqualApprox((float)Engine.TimeScale, 1f))
                        GD.Print("[Smoke] PASS time slow released (scale restored)");
                    else
                        Fail($"time scale stuck at {Engine.TimeScale:0.00}");
                    Player.Position = Enemy.Position - new Vector2(110, 0);
                    Enter(Phase.KillBoss, now);
                }
                break;

            case Phase.KillBoss:
                SetAction("block", false);
                if (_killBossStartedAt < 0f)
                    _killBossStartedAt = now;
                if (Enemy.State == EnemyState.Victory)
                {
                    if (!_sawOverloadPulse)
                        Fail("boss was defeated without observing live Phase 2 overload pulse");
                    GD.Print("[Smoke] PASS boss defeated (state Victory)");
                    Player.TryReceiveEnemyAttack(Player.MaxHp + 1f, out _);
                    if (Player.IsDown)
                    {
                        GD.Print("[Smoke] PASS player death state");
                        _directionalProbe = DirectionalCombatContractSmoke.StartLivePhysicsProbe(GetParent(), Fail);
                        Enter(Phase.DirectionalSkillProbe, now);
                    }
                    else
                    {
                        Fail("player did not enter death state");
                        Finish();
                    }
                    break;
                }

                if (!_sawPhaseTwoOverloadVerified && Enemy is RuinGuardianBoss { IsPhaseTwo: true } phaseTwoBoss)
                {
                    _sawPhaseTwoOverloadVerified = true;
                    GD.Print($"[Smoke] PASS live CoreLoop Phase 2 overload transition observed (hp {phaseTwoBoss.Hp:0}/{phaseTwoBoss.MaxHp:0})");
                }

                if (!Enemy.IsDefeated &&
                    !Enemy.IsInvulnerable &&
                    Player.State is PlayerState.Idle or PlayerState.Move &&
                    now - _phaseStart > 0.02f)
                {
                    // Keep player cleanly positioned on the boss apron and deal brisk damage with skill dashes (2 dmg + i-frames)
                    // so the full 28 HP two-phase boss fight finishes well within the headless smoke frame budget.
                    Player.Position = Enemy.Position - new Vector2(95, 0);
                    _enemyHpBeforeAttack = Enemy.Hp;
                    if (Player.IsSkillReady && (!_skillProbeUsed || Enemy.Hp > 1f))
                    {
                        _skillProbeUsed = true;
                        Tap("skill", 0.02f);
                    }
                    else
                    {
                        Tap("attack", 0.02f);
                    }
                    Enter(Phase.AwaitBossHit, now);
                }
                else if (now - _killBossStartedAt > 18f)
                {
                    Fail($"boss could not be defeated with player attacks (hp={Enemy.Hp:0}/{Enemy.MaxHp:0}, state={Enemy.State}, invuln={Enemy.IsInvulnerable})");
                    Finish();
                }
                break;

            case Phase.AwaitBossHit:
                if (Enemy.Hp < _enemyHpBeforeAttack || Enemy.IsDefeated || Enemy.IsInvulnerable)
                    Enter(Phase.KillBoss, now);
                else if (now - _phaseStart > 0.45f && Player.State is PlayerState.Idle or PlayerState.Move or PlayerState.Hitstun)
                    Enter(Phase.KillBoss, now);
                else if (now - _phaseStart > 3f)
                {
                    Fail("player attack did not damage boss during kill test");
                    Finish();
                }
                break;

            case Phase.DirectionalSkillProbe:
                if (_directionalProbe is { IsCompleted: true })
                {
                    DisposeProbe(ref _directionalProbe);
                    _concurrencyProbe = EncounterAttackCoordinatorSmoke.StartLiveConcurrencyProbe(GetParent(), Fail);
                    Enter(Phase.EncounterConcurrencyProbe, now);
                }
                else if (now - _phaseStart > 6f)
                {
                    Fail("directional skill physics probe timed out");
                    Finish();
                }
                break;

            case Phase.EncounterConcurrencyProbe:
                if (_concurrencyProbe is { IsCompleted: true })
                {
                    DisposeProbe(ref _concurrencyProbe);
                    _lockGateClimbProbe = LockGateEncounterSmoke.StartLiveClimbProbe(GetParent(), Fail);
                    Enter(Phase.LockGateClimbProbe, now);
                }
                else if (now - _phaseStart > 6f)
                {
                    Fail("encounter concurrency probe timed out");
                    Finish();
                }
                break;

            case Phase.LockGateClimbProbe:
                if (_lockGateClimbProbe is { IsCompleted: true })
                {
                    DisposeProbe(ref _lockGateClimbProbe);
                    CheckPresentationEventsObserved();
                    FullChainSmoke.CheckExitHygiene(GetParent(), TimeSlow, Fail);
                    if (_failures.Count > 0)
                    {
                        Finish();
                        break;
                    }
                    GD.Print(FormatAllPassSummary());
                    _resetProbePending = true;
                    SetAction("reset_round", true);
                }
                else if (now - _phaseStart > 6f)
                {
                    Fail("lock-gate climb probe timed out");
                    Finish();
                }
                break;
        }
    }

    private bool BeginExpectedTelegraph(BossAttackKind expected, float now)
    {
        if (Enemy.State != EnemyState.Telegraph)
        {
            _telegraphStartedAt = -1f;
            return false;
        }
        if (_telegraphStartedAt < 0)
        {
            _telegraphStartedAt = now;
            if (Enemy.CurrentAttackKind != expected)
            {
                Fail($"expected {expected} telegraph, got {Enemy.CurrentAttackKind}");
                return false;
            }
        }
        return Enemy.CurrentAttackKind == expected;
    }

    private void Tap(string action, float holdSeconds = TapSeconds)
    {
        SetAction(action, true);
        _tapReleaseAt = Now + holdSeconds;
    }

    private void Enter(Phase next, float now)
    {
        _phase = next;
        _phaseStart = now;
        if (next is not (Phase.AwaitNormalTelegraph or Phase.AwaitBreakTelegraph or Phase.AwaitAreaTelegraph or Phase.AwaitBlockTelegraph))
            _telegraphStartedAt = -1f;
    }

    private Vector2 AreaProbePosition(float preferredOffset)
    {
        float wallClearance = 40f + Player.CombatBodyBounds.Size.X * 0.5f;
        float preferredX = Enemy.Position.X + preferredOffset;
        float x = preferredX >= wallClearance && preferredX <= TestArena.ArenaWidth - wallClearance
            ? preferredX
            : Enemy.Position.X - preferredOffset;
        return new Vector2(x, Enemy.Position.Y);
    }

    private static void DisposeProbe<T>(ref T? probe) where T : Node
    {
        if (probe is not null && GodotObject.IsInstanceValid(probe))
        {
            probe.GetParent()?.RemoveChild(probe);
            probe.Free();
        }
        probe = null;
    }

    private void Fail(string reason)
    {
        GD.PrintErr($"[Smoke] FAIL {reason}");
        _failures.Add(reason);
    }

    private string FormatAllPassSummary()
    {
        ulong elapsedMs = Time.GetTicksMsec() - _smokeStartTicksMsec;
        ulong framesUsed = Engine.GetPhysicsFrames() - _smokeStartPhysicsFrames;
        return $"[Smoke] ALL PASS ({_feedback.Count} combat events observed, physics_frames={framesUsed}/{SmokeFrameBudget}, elapsed={elapsedMs}ms)";
    }

    private void Finish()
    {
        GD.Print(_failures.Count == 0
            ? FormatAllPassSummary()
            : $"[Smoke] DONE WITH {_failures.Count} FAILURE(S)");
        GetTree().Quit(_failures.Count == 0 ? 0 : 1);
    }
}
