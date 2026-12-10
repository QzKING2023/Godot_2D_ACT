using System;
using System.Collections.Generic;
using Godot;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Input;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;

namespace ACTSpike.ACT.HUD;

public readonly record struct KeyPromptItem(
    string KeyText,
    string ActionText,
    Color Accent,
    string PadText = "");

/// <summary>
/// Variant A formal Simplified Chinese HUD with angled HP / GUARD / TIME bars,
/// bottom-center Boss health bar, concise objective & combat event banners,
/// defeat overlay, and F3-toggled debug layer.
/// </summary>
public partial class CombatHud : Control
{
    private const float ViewportWidth = 1280f;
    private const float ViewportHeight = 720f;
    private const float TopBarX = 28f;
    private const float BarSkew = 8f;
    private const float BossBarWidth = 540f;
    private const float BossBarHeight = 12f;
    private const float BossPostureBarHeight = 7f;
    private const float BossBarBottomMargin = 56f;

    private static readonly Rect2 HpBarRect = new(TopBarX, 24f, 230f, 14f);
    private static readonly Rect2 GuardBarRect = new(TopBarX, 48f, 196f, 10f);
    private static readonly Rect2 TimeBarRect = new(TopBarX, 68f, 196f, 10f);
    private static readonly Rect2 ObjectivePillRect = new(390f, 20f, 500f, 32f);
    private static readonly Rect2 DebugPanelRect = new(24f, 96f, 560f, 194f);
    private static readonly Rect2 DefeatPanelRect = new(340f, 268f, 600f, 152f);

    private PlayerController? _player;
    private PlayerController? _subscribedPlayer;
    private StageEnemyRoster? _enemyRoster;
    private StageEnemyRoster? _subscribedRoster;
    private string _lastCombatLine = "";
    private string _lastTimeLine = "";
    private string _eventBannerText = "";
    private Color _eventBannerColor = RuinGeometryPalette.TelegraphNormal;
    private int _eventBannerFontSize = 24;
    private float _eventBannerExpiresAt = -1f;
    private float _eventBannerFadeDuration = 0.35f;
    private EnemyController? _postureBannerBoss;

    private string[] _promptBadgeTexts = Array.Empty<string>();
    private float[] _promptKeyWidths = Array.Empty<float>();
    private float[] _promptItemWidths = Array.Empty<float>();
    private readonly Vector2[] _gamepadBadgeOctagon = new Vector2[8];
    private bool _hasRenderSnapshot;
    private HudRenderSnapshot _renderSnapshot;

    internal int RedrawQueuedCount { get; private set; }

    private struct HudRenderSnapshot
    {
        public float PlayerHp;
        public float PlayerMaxHp;
        public float PlayerGuard;
        public float PlayerMaxGuard;
        public bool PlayerIsDown;
        public float TimeSlowFraction;
        public bool TimeSlowActive;
        public string ArenaMessage;
        public bool IsObjectiveCleared;
        public EnemyController? ActiveBoss;
        public bool BossDefeated;
        public float BossHp;
        public float BossMaxHp;
        public bool BossHasPosture;
        public float BossPostureRatio;
        public string EnemyDisplayName;
        public string BossDisplayName;
        public bool BannerActive;
        public string BannerText;
        public float BannerExpiresAt;
        public Color BannerColor;
        public int BannerFontSize;
        public InputDeviceKind PromptDevice;
        public int KeyPromptCount;
        public IReadOnlyList<KeyPromptItem>? KeyPromptsRef;
        public bool DebugOverlayVisible;
        public PlayerState DebugPlayerState;
        public string DebugCombatLine;
        public string DebugTimeLine;
        public double DebugTimeScale;
        public float DebugTimeResource;
        public int DebugRosterCount;
        public int DebugRosterAliveCount;
        public EnemyController? DebugPrimaryEnemy;
        public EnemyState DebugEnemyState;
        public float DebugEnemyHp;
        public float DebugEnemyMaxHp;
        public string DebugEnemyAttackName;
        public string DebugEnemyResponseHint;
    }

    public PlayerController Player
    {
        get => _player!;
        set
        {
            if (ReferenceEquals(_player, value)) return;
            UnsubscribePlayer();
            _player = value;
            if (IsInsideTree())
                SubscribePlayer();
        }
    }

    public const string DefaultBossDisplayName = "遗迹守卫";

    public StageEnemyRoster? EnemyRoster
    {
        get => _enemyRoster;
        set
        {
            if (ReferenceEquals(_enemyRoster, value)) return;
            UnsubscribeRoster();
            _enemyRoster = value;
            if (IsInsideTree())
                SubscribeRoster();
        }
    }
    public EnemyController? Enemy { get; set; }
    public TimeSlowManager TimeSlow { get; set; } = null!;
    public string ArenaMessage { get; set; } = "向右穿过试炼门柱，迎战遗迹守卫";
    public string EnemyDisplayName { get; set; } = "";
    public IReadOnlyList<KeyPromptItem> KeyPrompts { get; set; } = Array.Empty<KeyPromptItem>();
    public bool HasKeyPrompts => KeyPrompts.Count > 0;
    public InputDeviceKind ActivePromptDevice => ActInput.ActiveDevice;
    public bool IsObjectiveCleared { get; set; }

    public string ResolvePromptBadgeText(KeyPromptItem item)
        => ActInput.ActiveDevice == InputDeviceKind.Gamepad && !string.IsNullOrEmpty(item.PadText)
            ? item.PadText
            : item.KeyText;
    public bool DebugOverlayVisible { get; set; }

    public EnemyController? ActiveBoss
    {
        get
        {
            if (EnemyRoster is not null && GodotObject.IsInstanceValid(EnemyRoster))
            {
                EnemyController? boss = EnemyRoster.PrimaryBoss;
                return boss is not null && GodotObject.IsInstanceValid(boss) && boss.IsBoss ? boss : null;
            }
            return Enemy is not null && GodotObject.IsInstanceValid(Enemy) && Enemy.IsBoss ? Enemy : null;
        }
    }

    public bool IsBossHealthBarVisible => ActiveBoss is { IsDefeated: false };
    public bool IsBossPostureBarVisible => ActiveBoss is { IsDefeated: false, HasPosture: true };

    public string ActiveBossDisplayName
    {
        get
        {
            EnemyController? boss = ActiveBoss;
            if (boss is null) return "";
            if (!string.IsNullOrWhiteSpace(EnemyDisplayName))
                return EnemyDisplayName;
            return string.IsNullOrWhiteSpace(boss.DisplayName) ? DefaultBossDisplayName : boss.DisplayName;
        }
    }

    public string CurrentEventBannerText => NowSeconds < _eventBannerExpiresAt ? _eventBannerText : "";
    public string LastCombatLine => _lastCombatLine;
    public string LastTimeLine => _lastTimeLine;

    private static float NowSeconds => CombatClock.UnscaledNowSeconds;

    public void ReportCombat(string line) => _lastCombatLine = line;

    public void ReportTime(string line) => _lastTimeLine = line;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SubscribePlayer();
        SubscribeRoster();
        ActInput.ActiveDeviceChanged += OnActiveDeviceChanged;
    }

    public override void _ExitTree()
    {
        ActInput.ActiveDeviceChanged -= OnActiveDeviceChanged;
        UnsubscribePlayer();
        UnsubscribeRoster();
    }

    public override void _Input(InputEvent @event)
    {
        if (ActInput.ObserveInputEvent(@event))
            RequestRedraw();
    }

    private void OnActiveDeviceChanged(InputDeviceKind _) => RequestRedraw();

    public override void _Process(double delta)
    {
        if (_subscribedPlayer is null && _player is not null)
            SubscribePlayer();
        if (_subscribedRoster is null && _enemyRoster is not null)
            SubscribeRoster();

        if (ActInput.ToggleDebugPressed())
            DebugOverlayVisible = !DebugOverlayVisible;

        HudRenderSnapshot current = CaptureRenderSnapshot(out bool bannerFading);
        if (!_hasRenderSnapshot || bannerFading || HasSnapshotChanged(in current, in _renderSnapshot))
        {
            _renderSnapshot = current;
            _hasRenderSnapshot = true;
            RequestRedraw();
        }
    }

    private void RequestRedraw()
    {
        RedrawQueuedCount++;
        QueueRedraw();
    }

    private HudRenderSnapshot CaptureRenderSnapshot(out bool bannerFading)
    {
        EnemyController? boss = ActiveBoss;
        float bannerRemaining = _eventBannerExpiresAt - NowSeconds;
        bool bannerActive = bannerRemaining > 0f && !string.IsNullOrEmpty(_eventBannerText);
        bannerFading = bannerActive && bannerRemaining < _eventBannerFadeDuration;

        bool debugVisible = DebugOverlayVisible;
        EnemyController? debugPrimary = null;
        int rosterCount = -1;
        int rosterAlive = -1;
        if (debugVisible)
        {
            if (EnemyRoster is not null && GodotObject.IsInstanceValid(EnemyRoster) && EnemyRoster.Count > 0)
            {
                rosterCount = EnemyRoster.Count;
                rosterAlive = EnemyRoster.AliveCount;
                debugPrimary = EnemyRoster.PrimaryBoss ?? EnemyRoster.Enemies[0];
                if (debugPrimary is not null && !GodotObject.IsInstanceValid(debugPrimary))
                    debugPrimary = null;
            }
            else if (Enemy is not null && GodotObject.IsInstanceValid(Enemy))
            {
                debugPrimary = Enemy;
            }
        }

        return new HudRenderSnapshot
        {
            PlayerHp = _player?.Hp ?? 0f,
            PlayerMaxHp = _player?.MaxHp ?? 0f,
            PlayerGuard = _player?.Guard ?? 0f,
            PlayerMaxGuard = _player?.MaxGuard ?? 0f,
            PlayerIsDown = _player is { IsDown: true },
            TimeSlowFraction = TimeSlow is not null ? TimeSlow.ResourceFraction : 0f,
            TimeSlowActive = TimeSlow is { Active: true },
            ArenaMessage = ArenaMessage ?? "",
            IsObjectiveCleared = IsObjectiveCleared,
            ActiveBoss = boss,
            BossDefeated = boss is { IsDefeated: true },
            BossHp = boss is not null ? boss.Hp : 0f,
            BossMaxHp = boss is not null ? boss.MaxHp : 0f,
            BossHasPosture = boss is { HasPosture: true },
            BossPostureRatio = boss is not null ? boss.PostureRatio : 0f,
            EnemyDisplayName = EnemyDisplayName ?? "",
            BossDisplayName = boss is not null ? (boss.DisplayName ?? "") : "",
            BannerActive = bannerActive,
            BannerText = bannerActive ? _eventBannerText : "",
            BannerExpiresAt = bannerActive ? _eventBannerExpiresAt : -1f,
            BannerColor = bannerActive ? _eventBannerColor : default,
            BannerFontSize = bannerActive ? _eventBannerFontSize : 0,
            PromptDevice = ActInput.ActiveDevice,
            KeyPromptCount = KeyPrompts.Count,
            KeyPromptsRef = KeyPrompts,
            DebugOverlayVisible = debugVisible,
            DebugPlayerState = debugVisible && _player is not null ? _player.State : default,
            DebugCombatLine = debugVisible ? _lastCombatLine : "",
            DebugTimeLine = debugVisible ? _lastTimeLine : "",
            DebugTimeScale = debugVisible ? Engine.TimeScale : 0.0,
            DebugTimeResource = debugVisible && TimeSlow is not null ? TimeSlow.Resource : 0f,
            DebugRosterCount = rosterCount,
            DebugRosterAliveCount = rosterAlive,
            DebugPrimaryEnemy = debugPrimary,
            DebugEnemyState = debugPrimary is not null ? debugPrimary.State : default,
            DebugEnemyHp = debugPrimary is not null ? debugPrimary.Hp : 0f,
            DebugEnemyMaxHp = debugPrimary is not null ? debugPrimary.MaxHp : 0f,
            DebugEnemyAttackName = debugPrimary is not null ? debugPrimary.CurrentAttack.Name : "",
            DebugEnemyResponseHint = debugPrimary is not null ? debugPrimary.CurrentAttack.ResponseHint : ""
        };
    }

    private static bool HasSnapshotChanged(in HudRenderSnapshot a, in HudRenderSnapshot b)
    {
        if (ChangedFloat(a.PlayerHp, b.PlayerHp) ||
            ChangedFloat(a.PlayerMaxHp, b.PlayerMaxHp) ||
            ChangedFloat(a.PlayerGuard, b.PlayerGuard) ||
            ChangedFloat(a.PlayerMaxGuard, b.PlayerMaxGuard) ||
            a.PlayerIsDown != b.PlayerIsDown ||
            ChangedFloat(a.TimeSlowFraction, b.TimeSlowFraction) ||
            a.TimeSlowActive != b.TimeSlowActive ||
            !StringEquals(a.ArenaMessage, b.ArenaMessage) ||
            a.IsObjectiveCleared != b.IsObjectiveCleared ||
            !ReferenceEquals(a.ActiveBoss, b.ActiveBoss) ||
            a.BossDefeated != b.BossDefeated ||
            ChangedFloat(a.BossHp, b.BossHp) ||
            ChangedFloat(a.BossMaxHp, b.BossMaxHp) ||
            a.BossHasPosture != b.BossHasPosture ||
            ChangedFloat(a.BossPostureRatio, b.BossPostureRatio) ||
            !StringEquals(a.EnemyDisplayName, b.EnemyDisplayName) ||
            !StringEquals(a.BossDisplayName, b.BossDisplayName) ||
            a.BannerActive != b.BannerActive ||
            !StringEquals(a.BannerText, b.BannerText) ||
            a.BannerExpiresAt != b.BannerExpiresAt ||
            a.BannerColor != b.BannerColor ||
            a.BannerFontSize != b.BannerFontSize ||
            a.PromptDevice != b.PromptDevice ||
            a.KeyPromptCount != b.KeyPromptCount ||
            !ReferenceEquals(a.KeyPromptsRef, b.KeyPromptsRef) ||
            a.DebugOverlayVisible != b.DebugOverlayVisible)
        {
            return true;
        }

        if (!a.DebugOverlayVisible)
            return false;

        return a.DebugPlayerState != b.DebugPlayerState ||
               !StringEquals(a.DebugCombatLine, b.DebugCombatLine) ||
               !StringEquals(a.DebugTimeLine, b.DebugTimeLine) ||
               Math.Abs(a.DebugTimeScale - b.DebugTimeScale) > 0.0001 ||
               ChangedFloat(a.DebugTimeResource, b.DebugTimeResource) ||
               a.DebugRosterCount != b.DebugRosterCount ||
               a.DebugRosterAliveCount != b.DebugRosterAliveCount ||
               !ReferenceEquals(a.DebugPrimaryEnemy, b.DebugPrimaryEnemy) ||
               a.DebugEnemyState != b.DebugEnemyState ||
               ChangedFloat(a.DebugEnemyHp, b.DebugEnemyHp) ||
               ChangedFloat(a.DebugEnemyMaxHp, b.DebugEnemyMaxHp) ||
               !StringEquals(a.DebugEnemyAttackName, b.DebugEnemyAttackName) ||
               !StringEquals(a.DebugEnemyResponseHint, b.DebugEnemyResponseHint);
    }

    private static bool ChangedFloat(float current, float previous)
    {
        if (current == previous) return false;
        return Mathf.Abs(current - previous) > 0.0001f || current == 0f || previous == 0f;
    }

    private static bool StringEquals(string a, string b)
        => ReferenceEquals(a, b) || string.Equals(a, b, StringComparison.Ordinal);

    public override void _Draw()
    {
        Font font = UiFonts.Default;
        DrawTopLeftResourceBars(font);
        DrawObjectiveBanner(font);
        DrawTimeSlowIndicator(font);
        DrawBossHealthBar(font);
        DrawKeyPrompts(font);
        DrawCombatEventBanner(font);
        if (_player is { IsDown: true })
            DrawDefeatOverlay(font);
        if (DebugOverlayVisible)
            DrawDebugOverlay(font);
    }

    private void SubscribePlayer()
    {
        if (_player is null || ReferenceEquals(_subscribedPlayer, _player)) return;
        _player.DefenseResolved += OnPlayerDefenseResolved;
        _subscribedPlayer = _player;
    }

    private void UnsubscribePlayer()
    {
        if (_subscribedPlayer is null) return;
        _subscribedPlayer.DefenseResolved -= OnPlayerDefenseResolved;
        _subscribedPlayer = null;
    }

    private void SubscribeRoster()
    {
        if (_enemyRoster is null || !GodotObject.IsInstanceValid(_enemyRoster) || ReferenceEquals(_subscribedRoster, _enemyRoster))
            return;
        _enemyRoster.EnemyOverloadPulseTriggered += OnRosterEnemyOverloadPulseTriggered;
        _enemyRoster.EnemyPostureReduced += OnRosterEnemyPostureReduced;
        _enemyRoster.EnemyBladeCounterDeflected += OnRosterEnemyBladeCounterDeflected;
        _enemyRoster.EnemyPostureBreakChanged += OnRosterEnemyPostureBreakChanged;
        _subscribedRoster = _enemyRoster;
    }

    private void UnsubscribeRoster()
    {
        if (_subscribedRoster is null) return;
        if (GodotObject.IsInstanceValid(_subscribedRoster))
        {
            _subscribedRoster.EnemyOverloadPulseTriggered -= OnRosterEnemyOverloadPulseTriggered;
            _subscribedRoster.EnemyPostureReduced -= OnRosterEnemyPostureReduced;
            _subscribedRoster.EnemyBladeCounterDeflected -= OnRosterEnemyBladeCounterDeflected;
            _subscribedRoster.EnemyPostureBreakChanged -= OnRosterEnemyPostureBreakChanged;
        }
        ClearPostureBanner();
        _subscribedRoster = null;
    }

    private void OnRosterEnemyOverloadPulseTriggered(RosterEnemyOverloadPulseCue cue)
    {
        string rawName = !string.IsNullOrWhiteSpace(cue.Enemy?.DisplayName)
            ? cue.Enemy!.DisplayName
            : (!string.IsNullOrWhiteSpace(ActiveBossDisplayName) ? ActiveBossDisplayName : DefaultBossDisplayName);
        int sepIndex = rawName.IndexOf('·');
        string shortTitle = (sepIndex >= 0 ? rawName[..sepIndex] : rawName).Trim();
        if (string.IsNullOrEmpty(shortTitle))
            shortTitle = DefaultBossDisplayName;
        ShowEventBanner($"{shortTitle} · 过载二阶段", RuinGeometryPalette.HudBossOverloadBanner, 1.8f, 26);
    }

    private void OnRosterEnemyBladeCounterDeflected(RosterEnemyBladeCounterCue cue)
    {
        if (ReferenceEquals(cue.Enemy, ActiveBoss))
            ShowEventBanner("架刃当身 · 小心反击", RuinGeometryPalette.TelegraphNormal, 0.8f, 26);
    }

    private void OnRosterEnemyPostureReduced(RosterEnemyPostureReducedCue cue)
    {
        if (ReferenceEquals(cue.Enemy, ActiveBoss))
            RequestRedraw();
    }

    private void OnRosterEnemyPostureBreakChanged(RosterEnemyPostureBreakCue cue)
    {
        if (!cue.Cue.IsBroken)
        {
            if (ReferenceEquals(cue.Enemy, _postureBannerBoss))
                ClearPostureBanner();
            return;
        }
        if (!ReferenceEquals(cue.Enemy, ActiveBoss))
            return;

        _postureBannerBoss = cue.Enemy;
        ShowEventBanner("破防 · 架势崩解", RuinGeometryPalette.TelegraphNormal, cue.Cue.DurationSeconds, 26);
    }

    private void ClearPostureBanner()
    {
        if (_postureBannerBoss is null) return;
        _postureBannerBoss = null;
        _eventBannerExpiresAt = -1f;
    }

    private void OnPlayerDefenseResolved(PlayerDefenseCue cue)
    {
        if (ReferenceEquals(_postureBannerBoss, ActiveBoss) && ActiveBoss is { IsPostureBroken: true })
            return;
        if (cue.GuardBroken)
        {
            ShowEventBanner("破防硬直", RuinGeometryPalette.PlayerHead, 0.95f, 22);
        }
        else if (cue.Result == DefenseResult.Hit && cue.AttackKind == BossAttackKind.BreakGrab)
        {
            ShowEventBanner(cue.WasBlocking ? "护盾击破" : "破防受击", RuinGeometryPalette.HudBreakHit, 0.95f, 22);
        }
    }

    private void ShowEventBanner(string text, Color color, float durationSeconds, int fontSize)
    {
        _eventBannerText = text;
        _eventBannerColor = color;
        _eventBannerFontSize = fontSize;
        _eventBannerExpiresAt = NowSeconds + durationSeconds;
        _eventBannerFadeDuration = Mathf.Min(0.35f, durationSeconds * 0.4f);
    }

    private void DrawTopLeftResourceBars(Font font)
    {
        float hpFraction = _player is not null && _player.MaxHp > 0f ? _player.Hp / _player.MaxHp : 0f;
        float guardFraction = _player is not null && _player.MaxGuard > 0f ? _player.Guard / _player.MaxGuard : 0f;
        float timeFraction = TimeSlow is not null ? TimeSlow.ResourceFraction : 0f;

        DrawLabeledAngledBar(font, HpBarRect, hpFraction, RuinGeometryPalette.HudHp, "HP");
        DrawLabeledAngledBar(font, GuardBarRect, guardFraction, RuinGeometryPalette.HudGuard, "GUARD");
        DrawLabeledAngledBar(font, TimeBarRect, timeFraction, RuinGeometryPalette.HudTime, "TIME");
    }

    private void DrawLabeledAngledBar(Font font, Rect2 rect, float fraction, Color fillColor, string label)
    {
        GeometricDraw.AngledBar(this, rect, fraction, RuinGeometryPalette.HudPanelDark, fillColor, BarSkew);
        DrawString(font, new Vector2(rect.End.X + 8f, rect.End.Y - 1f),
            label, HorizontalAlignment.Left, -1, 12, RuinGeometryPalette.HudTextLight with { A = 0.85f });
    }

    private void DrawObjectiveBanner(Font font)
    {
        if (string.IsNullOrWhiteSpace(ArenaMessage)) return;

        Color accent = IsObjectiveCleared ? RuinGeometryPalette.GateUnlocked : RuinGeometryPalette.PlatformTopLit;

        GeometricDraw.AngledBar(this, ObjectivePillRect, 1f, RuinGeometryPalette.HudPanelDark, RuinGeometryPalette.HudPanelDark, skew: 10f);
        DrawRect(new Rect2(ObjectivePillRect.Position.X, ObjectivePillRect.End.Y - 2f, ObjectivePillRect.Size.X - 10f, 2f), accent with { A = 0.7f });
        GeometricDraw.Diamond(this, new Vector2(ObjectivePillRect.Position.X + 16f, ObjectivePillRect.GetCenter().Y), 4f, 5f, accent);

        float baselineY = GeometricMenuController.CenteredBaselineY(ObjectivePillRect, font, 15);
        DrawString(font, new Vector2(ObjectivePillRect.Position.X + 28f, baselineY),
            ArenaMessage, HorizontalAlignment.Center, ObjectivePillRect.Size.X - 44f, 15, RuinGeometryPalette.HudTextLight);
    }

    private void DrawTimeSlowIndicator(Font font)
    {
        if (TimeSlow is null || !TimeSlow.Active) return;

        var badgeRect = new Rect2(ViewportWidth - 178f, 22f, 150f, 30f);
        GeometricDraw.AngledBar(this, badgeRect, 1f, RuinGeometryPalette.HudPanelDark, RuinGeometryPalette.TimeSlowField with { A = 0.85f }, skew: 8f);
        GeometricDraw.Diamond(this, new Vector2(badgeRect.Position.X + 16f, badgeRect.GetCenter().Y), 4.5f, 6f, RuinGeometryPalette.PlayerShieldEdge);
        float baselineY = GeometricMenuController.CenteredBaselineY(badgeRect, font, 15);
        DrawString(font, new Vector2(badgeRect.Position.X + 28f, baselineY),
            "时缓展开", HorizontalAlignment.Left, -1, 15, RuinGeometryPalette.PlayerShieldEdge);
    }

    private void DrawBossHealthBar(Font font)
    {
        EnemyController? boss = ActiveBoss;
        if (boss is null || boss.IsDefeated) return;

        float bx = (ViewportWidth - BossBarWidth) * 0.5f;
        float by = ViewportHeight - BossBarBottomMargin;
        float fraction = boss.MaxHp > 0f ? Mathf.Clamp(boss.Hp / boss.MaxHp, 0f, 1f) : 0f;
        string title = ActiveBossDisplayName;

        DrawString(font, new Vector2(bx, by - 10f), title, HorizontalAlignment.Left, -1, 15, RuinGeometryPalette.HudBossTitle);

        var bgRect = new Rect2(bx, by, BossBarWidth, BossBarHeight);
        DrawRect(bgRect, RuinGeometryPalette.HudPanelDark);
        if (fraction > 0f)
            DrawRect(new Rect2(bx, by, BossBarWidth * fraction, BossBarHeight), RuinGeometryPalette.HudBossHp);
        DrawRect(bgRect, RuinGeometryPalette.PlatformTopLit with { A = 0.65f }, filled: false, width: 1.5f);
        if (IsBossPostureBarVisible)
        {
            var postureRect = new Rect2(bx, bgRect.End.Y + 2f, BossBarWidth, BossPostureBarHeight);
            GeometricDraw.AngledBar(this, postureRect, boss.PostureRatio, RuinGeometryPalette.HudPanelDark,
                RuinGeometryPalette.TelegraphNormal, BarSkew);
        }
    }

    private void DrawKeyPrompts(Font font)
    {
        if (KeyPrompts.Count == 0 || IsBossHealthBarVisible)
            return;

        bool isGamepad = ActInput.ActiveDevice == InputDeviceKind.Gamepad;
        string deviceTag = isGamepad ? "手柄" : "键鼠";
        Color deviceAccent = isGamepad ? RuinGeometryPalette.DodgeTeal : RuinGeometryPalette.PlatformTopLit;

        const int tagFontSize = 12;
        const int keyFontSize = 13;
        const int actionFontSize = 14;
        const float keyHeight = 28f;
        const float keyPadX = 12f;
        const float keySkew = 6f;
        const float keyActionGap = 9f;
        const float itemGap = 24f;
        const float tagGap = 18f;
        const float stripPadX = 22f;
        const float stripHeight = 46f;
        const float stripY = 632f;

        float tagTextWidth = font.GetStringSize(deviceTag, HorizontalAlignment.Left, -1, tagFontSize).X;
        float tagWidth = tagTextWidth + 24f;

        int count = KeyPrompts.Count;
        if (_promptBadgeTexts.Length < count)
        {
            _promptBadgeTexts = new string[count];
            _promptKeyWidths = new float[count];
            _promptItemWidths = new float[count];
        }
        float itemsTotalWidth = 0f;

        for (int i = 0; i < count; i++)
        {
            KeyPromptItem item = KeyPrompts[i];
            string badgeText = ResolvePromptBadgeText(item);
            _promptBadgeTexts[i] = badgeText;
            float keyTextWidth = font.GetStringSize(badgeText, HorizontalAlignment.Left, -1, keyFontSize).X;
            float actionTextWidth = font.GetStringSize(item.ActionText, HorizontalAlignment.Left, -1, actionFontSize).X;
            float kw = Mathf.Max(36f, keyTextWidth + keyPadX * 2f + (isGamepad ? 4f : keySkew * 0.5f));
            _promptKeyWidths[i] = kw;
            _promptItemWidths[i] = kw + keyActionGap + actionTextWidth;
            itemsTotalWidth += _promptItemWidths[i];
            if (i > 0)
                itemsTotalWidth += itemGap;
        }

        float contentWidth = tagWidth + tagGap + itemsTotalWidth;
        float stripWidth = Mathf.Min(ViewportWidth - 64f, contentWidth + stripPadX * 2f);
        float stripX = (ViewportWidth - stripWidth) * 0.5f;
        var stripRect = new Rect2(stripX, stripY, stripWidth, stripHeight);

        GeometricDraw.SkewedRect(this, stripRect, 10f,
            RuinGeometryPalette.HudPanelDark with { A = 0.90f },
            deviceAccent with { A = 0.50f }, 1.6f);
        DrawRect(new Rect2(stripX + 8f, stripY, stripWidth - 18f, 2f), deviceAccent with { A = 0.65f });

        float cursorX = (ViewportWidth - contentWidth) * 0.5f;
        float keyY = stripY + (stripHeight - keyHeight) * 0.5f;
        float actionBaselineY = GeometricMenuController.CenteredBaselineY(stripRect, font, actionFontSize);

        // Active device tag badge on the left edge of the strip
        var tagRect = new Rect2(cursorX, stripY + (stripHeight - 22f) * 0.5f, tagWidth, 22f);
        GeometricDraw.SkewedRect(this, tagRect, 5f, deviceAccent with { A = 0.20f }, deviceAccent with { A = 0.85f }, 1.4f);
        GeometricDraw.Diamond(this, new Vector2(tagRect.Position.X + 9f, tagRect.GetCenter().Y), 3f, 4f, deviceAccent);
        float tagBaselineY = GeometricMenuController.CenteredBaselineY(tagRect, font, tagFontSize);
        DrawString(font, new Vector2(tagRect.Position.X + 16f, tagBaselineY),
            deviceTag, HorizontalAlignment.Left, -1, tagFontSize, deviceAccent);

        cursorX += tagWidth + tagGap;

        for (int i = 0; i < count; i++)
        {
            if (i > 0)
            {
                float sepX = cursorX - itemGap * 0.5f;
                DrawLine(new Vector2(sepX + 2f, stripY + 10f), new Vector2(sepX - 2f, stripY + stripHeight - 10f),
                    RuinGeometryPalette.GateLocked with { A = 0.65f }, 1.5f, true);
            }

            KeyPromptItem item = KeyPrompts[i];
            var keyRect = new Rect2(cursorX, keyY, _promptKeyWidths[i], keyHeight);
            if (isGamepad)
                DrawGamepadButtonBadge(keyRect, item.Accent);
            else
                GeometricDraw.SkewedRect(this, keyRect, keySkew, RuinGeometryPalette.MenuOptionSelectedFill, item.Accent, 1.9f);

            float keyBaselineY = GeometricMenuController.CenteredBaselineY(keyRect, font, keyFontSize);
            float labelOffsetX = isGamepad ? 0f : -keySkew * 0.35f;
            DrawString(font, new Vector2(keyRect.Position.X + labelOffsetX, keyBaselineY),
                _promptBadgeTexts[i], HorizontalAlignment.Center, keyRect.Size.X, keyFontSize, RuinGeometryPalette.HudTextLight);

            DrawString(font, new Vector2(keyRect.End.X + keyActionGap, actionBaselineY),
                item.ActionText, HorizontalAlignment.Left, -1, actionFontSize, RuinGeometryPalette.HudTextLight);

            cursorX += _promptItemWidths[i] + itemGap;
        }

        if (_promptBadgeTexts.Length > count)
            Array.Clear(_promptBadgeTexts, count, _promptBadgeTexts.Length - count);
    }

    private void DrawGamepadButtonBadge(Rect2 rect, Color accent)
    {
        const float chamfer = 6f;
        Vector2 p = rect.Position;
        float w = rect.Size.X;
        float h = rect.Size.Y;
        _gamepadBadgeOctagon[0] = new Vector2(p.X + chamfer, p.Y);
        _gamepadBadgeOctagon[1] = new Vector2(p.X + w - chamfer, p.Y);
        _gamepadBadgeOctagon[2] = new Vector2(p.X + w, p.Y + chamfer);
        _gamepadBadgeOctagon[3] = new Vector2(p.X + w, p.Y + h - chamfer);
        _gamepadBadgeOctagon[4] = new Vector2(p.X + w - chamfer, p.Y + h);
        _gamepadBadgeOctagon[5] = new Vector2(p.X + chamfer, p.Y + h);
        _gamepadBadgeOctagon[6] = new Vector2(p.X, p.Y + h - chamfer);
        _gamepadBadgeOctagon[7] = new Vector2(p.X, p.Y + chamfer);
        GeometricDraw.FillAndStrokePolygon(this, _gamepadBadgeOctagon, RuinGeometryPalette.MenuOptionSelectedFill, accent, 2.0f);
    }

    private void DrawCombatEventBanner(Font font)
    {
        float remaining = _eventBannerExpiresAt - NowSeconds;
        if (remaining <= 0f || string.IsNullOrEmpty(_eventBannerText)) return;

        float alpha = remaining < _eventBannerFadeDuration
            ? Mathf.Clamp(remaining / _eventBannerFadeDuration, 0f, 1f)
            : 1f;
        Color color = _eventBannerColor with { A = _eventBannerColor.A * alpha };
        Color shadow = RuinGeometryPalette.HudBannerShadow with { A = 0.72f * alpha };

        var pos = new Vector2(ViewportWidth * 0.5f - 220f, 120f);
        DrawString(font, pos + new Vector2(2f, 2f), _eventBannerText, HorizontalAlignment.Center, 440f, _eventBannerFontSize, shadow);
        DrawString(font, pos, _eventBannerText, HorizontalAlignment.Center, 440f, _eventBannerFontSize, color);
    }

    private void DrawDefeatOverlay(Font font)
    {
        DrawRect(new Rect2(0f, 0f, ViewportWidth, ViewportHeight), RuinGeometryPalette.HudDefeatBackdrop);

        Vector2 p = DefeatPanelRect.Position;
        float w = DefeatPanelRect.Size.X;
        const float skew = 14f;

        GeometricDraw.SkewedRect(this, DefeatPanelRect, skew,
            RuinGeometryPalette.HudPanelDark with { A = 0.92f }, RuinGeometryPalette.HudHp, 2f);

        DrawString(font, new Vector2(p.X, p.Y + 68f),
            "已倒下", HorizontalAlignment.Center, w - skew, 40, RuinGeometryPalette.HudHp);
        string defeatHint = ActInput.ActiveDevice == InputDeviceKind.Gamepad
            ? "按 View 重置当前关 · 按 Start 打开菜单"
            : "按 R 重置当前关 · 按 Esc 打开菜单";
        DrawString(font, new Vector2(p.X, p.Y + 112f),
            defeatHint, HorizontalAlignment.Center, w - skew, 17, RuinGeometryPalette.HudTextLight);
    }

    private void DrawDebugOverlay(Font font)
    {
        DrawRect(DebugPanelRect, RuinGeometryPalette.HudPanelDark with { A = 0.90f });
        DrawRect(DebugPanelRect, RuinGeometryPalette.GateLocked, filled: false, width: 1.5f);

        float x = DebugPanelRect.Position.X + 14f;
        float y = DebugPanelRect.Position.Y + 24f;
        const float lineStep = 23f;

        DrawString(font, new Vector2(x, y), "[F3 调试覆盖层]", HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.TelegraphNormal);
        y += lineStep;

        if (_player is not null)
        {
            DrawString(font, new Vector2(x, y),
                $"Player: {_player.State}  HP {_player.Hp:0}/{_player.MaxHp:0}  Guard {_player.Guard:0}/{_player.MaxGuard:0}  Down={_player.IsDown}",
                HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.HudTextLight);
        }
        y += lineStep;

        if (EnemyRoster is not null && GodotObject.IsInstanceValid(EnemyRoster) && EnemyRoster.Count > 0)
        {
            EnemyController? primary = EnemyRoster.PrimaryBoss ?? EnemyRoster.Enemies[0];
            if (EnemyRoster.Count == 1 && primary is not null && GodotObject.IsInstanceValid(primary))
            {
                DrawString(font, new Vector2(x, y),
                    $"Enemy [{primary.DisplayName}]: {primary.State}  HP {primary.Hp:0}/{primary.MaxHp:0}  Attack: {primary.CurrentAttack.Name}",
                    HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.HudDebugEnemy);
            }
            else
            {
                string focus = primary is not null && GodotObject.IsInstanceValid(primary)
                    ? $"{primary.DisplayName} {primary.State} {primary.Hp:0}/{primary.MaxHp:0}"
                    : "none";
                DrawString(font, new Vector2(x, y),
                    $"Enemies: {EnemyRoster.AliveCount}/{EnemyRoster.Count} alive  Focus: {focus}",
                    HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.HudDebugEnemy);
            }
        }
        else if (Enemy is not null && GodotObject.IsInstanceValid(Enemy))
        {
            DrawString(font, new Vector2(x, y),
                $"Enemy: {Enemy.State}  HP {Enemy.Hp:0}/{Enemy.MaxHp:0}  Attack: {Enemy.CurrentAttack.Name} ({Enemy.CurrentAttack.ResponseHint})",
                HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.HudDebugEnemy);
        }
        else
        {
            DrawString(font, new Vector2(x, y),
                "Enemy: none (non-combat / traversal stage)",
                HorizontalAlignment.Left, -1, 14, RuinGeometryPalette.HudTextLight with { A = 0.7f });
        }
        y += lineStep;

        DrawString(font, new Vector2(x, y), $"Combat: {_lastCombatLine}", HorizontalAlignment.Left, -1, 13, RuinGeometryPalette.HudDebugCombat);
        y += lineStep;

        float res = TimeSlow is not null ? TimeSlow.Resource : 0f;
        DrawString(font, new Vector2(x, y),
            $"Time: {_lastTimeLine} | Scale={Engine.TimeScale:0.00} Res={res:0.0}",
            HorizontalAlignment.Left, -1, 13, RuinGeometryPalette.HudDebugTime);
        y += lineStep;

        DrawString(font, new Vector2(x, y),
            "Keys: A/D Space J Shift Ctrl Q K R Esc F3",
            HorizontalAlignment.Left, -1, 12, RuinGeometryPalette.HudDebugHint);
        y += 18f;

        DrawString(font, new Vector2(x, y),
            "Pad: LS Move  A Jump  X Atk  B Dodge  RB Block  LB Slow  Y Skill  Start Pause",
            HorizontalAlignment.Left, -1, 12, RuinGeometryPalette.HudDebugHint);
    }
}
