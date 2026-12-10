using ACTSpike.ACT.Core;
using ACTSpike.ACT.Input;
using Godot;

namespace ACTSpike.ACT.Visual;

public static class VictoryReportCard
{
    private static readonly Rect2 CardPanelRect = new(340f, 118f, 620f, 448f);

    public static void Draw(Control canvas, Font font, CombatReport? report)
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
        canvas.DrawString(font, badge + new Vector2(-58f, 18f), report?.Rating ?? "—",
            HorizontalAlignment.Center, 116f, 54, accent);

        DrawMetric(canvas, font, new Vector2(575f, 238f), "净耗时",
            report is { } elapsed ? $"{elapsed.ElapsedCombatSeconds:0.0} 秒" : "—");
        DrawMetric(canvas, font, new Vector2(752f, 238f), "受击次数", report?.HitsTaken.ToString() ?? "—");
        DrawMetric(canvas, font, new Vector2(575f, 313f), "完美防御",
            report is { } defense ? (defense.PerfectBlocks + defense.PerfectDodges).ToString() : "—");
        DrawMetric(canvas, font, new Vector2(752f, 313f), "架势击破", report?.PostureBreaks.ToString() ?? "—");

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
}
