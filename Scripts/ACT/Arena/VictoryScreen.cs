using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Core;
using ACTSpike.ACT.Input;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Arena;

/// <summary>
/// Upgraded Simplified Chinese victory screen reusing RuinEnvironmentLayer (RuinStageTheme.Victory),
/// GeometricDraw, RuinGeometryPalette, GeometricMenuPanel, and UiFonts.Default.
/// Supports keyboard, Xbox controller, mouse hover/click, and R rematch shortcut.
/// </summary>
public partial class VictoryScreen : Node2D
{
    private static readonly MenuOptionLayout OptionLayout = new(485f, 398f, 310f, 48f, 16f);
    private static readonly Rect2 CardPanelRect = new(340f, 118f, 620f, 448f);

    private GeometricMenuController _menu = null!;
    private GeometricMenuPanel _menuPanel = null!;

    internal CombatReport? Report { get; set; }

    public int SelectedIndex => _menu.SelectedIndex;
    public IReadOnlyList<string> OptionLabels => _menu.OptionLabels;

    public override void _Ready()
    {
        TimeSlowManager.EnsureNormalScale();
        GetTree().Paused = false;

        if (Report is null && GetNodeOrNull<RunSession>("/root/RunSession")?.Telemetry is { HasCombat: true } telemetry)
            Report = telemetry.Snapshot();
        if (Report is { } report && DisplayServer.GetName() != "headless" && OS.GetEnvironment("ACT_SMOKE") != "1")
            SaveTelemetry(report);

        RuinEnvironmentLayer.CreateMenuBackdrop(this, RuinStageTheme.Victory);

        _menu = new GeometricMenuController(
            new GeometricMenuController.Option("再战 Boss", RematchBoss),
            new GeometricMenuController.Option("返回标题", ReturnToTitle));

        _menuPanel = GeometricMenuPanel.Attach(
            this,
            "VictoryUILayer",
            "VictoryCanvas",
            _menu,
            OptionLayout,
            optionFontSize: 20,
            optionSkew: 12f,
            DrawVictoryHeader);
    }

    public override void _Process(double delta)
    {
        if (_menuPanel.IsTransitioning) return;

        if (ActInput.ResetPressed())
        {
            RematchBoss();
            return;
        }

        _menuPanel.PollStickNavigation();
    }

    public override void _UnhandledInput(InputEvent @event)
    {
        if (_menuPanel.IsTransitioning) return;

        if (ActInput.IsMenuBackEvent(@event))
        {
            GetViewport()?.SetInputAsHandled();
            ReturnToTitle();
            return;
        }

        _menuPanel.HandleUnhandledInput(this, @event);
    }

    public void MoveSelection(int delta)
    {
        _menu.MoveSelection(delta);
        _menuPanel.Redraw();
    }

    private void DrawVictoryHeader(Control canvas, Font font)
    {
        // Centered translucent monolith scrim so Victory typography pops over the sunset horizon
        GeometricDraw.SkewedRect(canvas, CardPanelRect, 28f,
            RuinGeometryPalette.HudPanelDark with { A = 0.80f }, RuinGeometryPalette.PlatformTopLit, 2f);

        Color accent = RuinGeometryPalette.GateUnlocked;
        GeometricMenuPanel.DrawShadowedText(canvas, font, new Vector2(350f, 181f),
            "高塔裁决者已击破", HorizontalAlignment.Center, 580f, 32,
            accent, RuinGeometryPalette.PlatformShadow, new Vector2(2f, 3f));

        Vector2 badge = new(475f, 285f);
        GeometricDraw.Diamond(canvas, badge, 78f, 78f, accent);
        GeometricDraw.Diamond(canvas, badge, 74f, 74f, RuinGeometryPalette.HudPanelDark);
        GeometricDraw.Diamond(canvas, badge, 64f, 64f, RuinGeometryPalette.PlatformShadow);
        canvas.DrawString(font, badge + new Vector2(-58f, 18f), Report?.Rating ?? "—",
            HorizontalAlignment.Center, 116f, 54, accent);

        DrawMetric(canvas, font, new Vector2(575f, 238f), "净耗时",
            Report is { } elapsed ? $"{elapsed.ElapsedCombatSeconds:0.0} 秒" : "—");
        DrawMetric(canvas, font, new Vector2(752f, 238f), "受击次数", Report?.HitsTaken.ToString() ?? "—");
        DrawMetric(canvas, font, new Vector2(575f, 313f), "完美防御",
            Report is { } defense ? (defense.PerfectBlocks + defense.PerfectDodges).ToString() : "—");
        DrawMetric(canvas, font, new Vector2(752f, 313f), "架势击破", Report?.PostureBreaks.ToString() ?? "—");

        string victoryHint = ActInput.ActiveDevice == InputDeviceKind.Gamepad
            ? "左摇杆 / 方向键 选择   A 确认   B 返回标题"
            : "W / S 选择   Enter / Space / J 确认   R 立即再战   Esc 返回标题";
        canvas.DrawString(font, new Vector2(340f, 540f),
            victoryHint,
            HorizontalAlignment.Center, 580f, 13, RuinGeometryPalette.HudTextLight with { A = 0.72f });
    }

    private static void DrawMetric(Control canvas, Font font, Vector2 position, string label, string value)
    {
        canvas.DrawString(font, position, label, HorizontalAlignment.Left, -1f, 17, RuinGeometryPalette.HudBossTitle);
        canvas.DrawString(font, position + new Vector2(0f, 31f), value,
            HorizontalAlignment.Left, -1f, 24, RuinGeometryPalette.HudTextLight);
    }

    private static void SaveTelemetry(CombatReport report)
    {
        using var file = FileAccess.Open("user://combat_telemetry_latest.json", FileAccess.ModeFlags.Write);
        if (file is null)
        {
            GD.PushWarning($"[Telemetry] {FileAccess.GetOpenError()}");
            return;
        }

        file.StoreString(JsonSerializer.Serialize(report, new JsonSerializerOptions
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter<CombatRunMode>() }
        }));
    }

    private void RematchBoss()
    {
        GetNodeOrNull<RunSession>("/root/RunSession")?.StartRun(CombatRunMode.BossChallenge);
        _menuPanel.TransitionTo(this, "res://Scenes/TowerThroneRoom.tscn");
    }

    private void ReturnToTitle() => _menuPanel.TransitionTo(this, "res://Scenes/Title.tscn");
}
