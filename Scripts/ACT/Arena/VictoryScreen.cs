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
            (canvas, font) => VictoryReportCard.Draw(canvas, font, Report));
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
