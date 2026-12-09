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
        float halfWidth = bounds.Size.X * 0.5f;
        float height = bounds.Size.Y;
        Vector2[] crest =
        {
            new(-halfWidth, 0f), new(-halfWidth * 0.68f, -height * 0.34f),
            new(-halfWidth * 0.60f, -height), new(halfWidth * 0.28f, -height * 0.73f),
            new(halfWidth, -height * 0.34f), new(halfWidth, 0f)
        };
        GeometricDraw.FillAndStrokePolygon(this,
            GeometricDraw.TransformPoints(crest, Vector2.Zero, wave.TravelDirection, 1f),
            crimson with { A = 0.48f }, crimson, 2f);
        GeometricDraw.FillPolygon(this, GeometricDraw.TransformPoints(
            new Vector2[] { new(-halfWidth * 0.60f, -height), new(halfWidth, -height * 0.34f), new(0f, 0f) },
            Vector2.Zero, wave.TravelDirection, 1f), RuinGeometryPalette.BossOverloadFissureCore);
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
        DrawArc(Vector2.Zero, ring.Radius, 0f, Mathf.Tau, 48, violet with { A = 0.55f }, 2f, true);
        float radius = Mathf.Lerp(4f, ring.Radius, ring.FuseRemaining);
        DrawArc(Vector2.Zero, radius, 0f, Mathf.Tau, 48, violet, 3f, true);
        GeometricDraw.Diamond(this, Vector2.Zero, 5f, 9f, RuinGeometryPalette.DelayedAreaCountdown);
    }
}
