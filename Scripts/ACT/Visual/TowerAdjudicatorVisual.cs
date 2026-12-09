using ACTSpike.ACT.Enemy;
using Godot;

namespace ACTSpike.ACT.Visual;

/// <summary>Phase-one aim cue for the Tower Adjudicator's physical blades.</summary>
public partial class TowerAdjudicatorVisual : EnemyVisual
{
    protected override void DrawTelegraphOrStrike()
    {
        if (BoundEnemy is not TowerAdjudicatorBoss { IsUsingBladeVolley: true } boss)
        {
            base.DrawTelegraphOrStrike();
            return;
        }

        Vector2 muzzle = ToLocal(boss.BladeMuzzle);
        if (boss.State == EnemyState.Telegraph)
        {
            float progress = boss.TelegraphProgress;
            Vector2 aim = ToLocal(boss.BladeAimPoint);
            Color gold = RuinGeometryPalette.TelegraphNormal with { A = 0.45f + 0.55f * progress };
            DrawLine(muzzle, aim, gold, Mathf.Lerp(3.4f, 1.8f, progress), true);
            float radius = Mathf.Lerp(14f, 4f, progress);
            GeometricDraw.Diamond(this, muzzle, radius * 0.66f, radius, gold);
        }
        else if (StrikeFlash > 0f)
        {
            Vector2 end = muzzle + boss.BladeAimDirection * 74f;
            DrawLine(muzzle, end, RuinGeometryPalette.SlashInnerGold, 3f, true);
        }
    }
}
