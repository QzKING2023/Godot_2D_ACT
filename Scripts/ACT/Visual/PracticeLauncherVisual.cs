using Godot;

namespace ACTSpike.ACT.Visual;

public partial class PracticeLauncherVisual : Node2D
{
    public override void _Draw()
    {
        GeometricDraw.SkewedRect(this, new Rect2(4f, -14f, 44f, 33f), 9f,
            RuinGeometryPalette.PlatformShadow, RuinGeometryPalette.PlatformTopLit, 2f);
        GeometricDraw.Diamond(this, Vector2.Zero, 12f, 10f, RuinGeometryPalette.TelegraphNormal);
    }
}
