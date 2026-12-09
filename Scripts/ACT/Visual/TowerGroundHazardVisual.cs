using ACTSpike.ACT.Combat;
using Godot;

namespace ACTSpike.ACT.Visual;

internal partial class TowerShockwaveVisual : Node2D
{
    public override void _Ready() => ZIndex = 6;

    public override void _Draw()
    {
        if (GetParent() is not TowerShockwave wave)
            return;

        Rect2 bounds = wave.Footprint;
        Color crimson = RuinGeometryPalette.TelegraphBreakGrab;
        DrawRect(bounds, crimson with { A = 0.35f });
        DrawLine(bounds.Position, new Vector2(bounds.End.X, bounds.Position.Y), crimson, 3f, true);
        GeometricDraw.Diamond(this, bounds.GetCenter(), bounds.Size.X * 0.5f, bounds.Size.Y * 0.5f, crimson);
    }
}

internal partial class TowerJudgmentRingVisual : Node2D
{
    public override void _Ready() => ZIndex = 5;

    public override void _Process(double delta) => QueueRedraw();

    public override void _Draw()
    {
        if (GetParent() is not TowerJudgmentRing ring)
            return;

        Color violet = RuinGeometryPalette.TelegraphDelayedArea;
        DrawCircle(Vector2.Zero, ring.Radius, violet with { A = 0.09f });
        DrawArc(Vector2.Zero, ring.Radius, Mathf.Pi, Mathf.Tau, 48, violet with { A = 0.55f }, 2f, true);
        float radius = Mathf.Lerp(4f, ring.Radius, ring.FuseRemaining);
        DrawArc(Vector2.Zero, radius, Mathf.Pi, Mathf.Tau, 48, violet, 3f, true);
    }
}
