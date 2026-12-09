using ACTSpike.ACT.Combat;
using ACTSpike.ACT.Enemy;
using Godot;

namespace ACTSpike.ACT.Visual;

/// <summary>Distinct ground and blade cues for the Tower Adjudicator.</summary>
public partial class TowerAdjudicatorVisual : EnemyVisual
{
    private const float ArmorScale = 1.45f;
    private const float RingReforgeSeconds = 0.86f;
    private const float ReleaseTrailSeconds = 0.13f;
    private readonly float[] _ringReleasedAt = { float.NegativeInfinity, float.NegativeInfinity, float.NegativeInfinity };
    private readonly Vector2[] _ringReleaseStarts = new Vector2[3];
    private readonly Vector2[] _ringReleaseEnds = new Vector2[3];
    private TowerAdjudicatorBoss? _boss;
    private float? _postureBrokeAt;

    public override void _Ready()
    {
        base._Ready();
        _boss = GetParent() as TowerAdjudicatorBoss;
        if (_boss is not null)
        {
            _boss.ProjectileFired += OnBladeReleased;
            _boss.PostureBreakChanged += OnPostureChanged;
        }
    }

    public override void _ExitTree()
    {
        if (_boss is not null && IsInstanceValid(_boss))
        {
            _boss.ProjectileFired -= OnBladeReleased;
            _boss.PostureBreakChanged -= OnPostureChanged;
        }
        base._ExitTree();
    }

    private void OnBladeReleased(EnemyProjectileFiredCue cue)
    {
        int oldest = 0;
        for (int i = 1; i < _ringReleasedAt.Length; i++)
        {
            if (_ringReleasedAt[i] < _ringReleasedAt[oldest])
                oldest = i;
        }
        if (_boss is not null)
        {
            _ringReleaseStarts[oldest] = ToGlobal(HoverOffset(_boss, oldest));
            _ringReleaseEnds[oldest] = cue.Origin;
        }
        _ringReleasedAt[oldest] = RealElapsedSec;
    }

    private void OnPostureChanged(EnemyPostureBreakCue cue)
    {
        _postureBrokeAt = cue.IsBroken ? RealElapsedSec : null;
        if (!cue.IsBroken)
            System.Array.Fill(_ringReleasedAt, float.NegativeInfinity);
    }

    protected override void DrawBody()
    {
        if (BoundEnemy is not TowerAdjudicatorBoss boss)
            return;

        bool broken = boss.IsPostureBroken || boss.IsDefeated;
        Vector2 origin = ComputeMonolithBodyOrigin();
        if (broken)
            origin = new Vector2(0f, 22f);
        else
            origin.X *= 0.42f;

        Color iron = boss.IsDefeated ? RuinGeometryPalette.BossDefeatedShadow : RuinGeometryPalette.TowerArmorShadow;
        Color bronze = boss.IsDefeated ? RuinGeometryPalette.BossDefeatedLit : RuinGeometryPalette.TowerArmorBronze;
        Color trim = IsHitFlashing ? Colors.White : RuinGeometryPalette.BossPauldronHighlight;
        Color core = boss.IsDefeated ? RuinGeometryPalette.BossDefeatedEye : RuinGeometryPalette.BossOverloadFissureCore;
        float lean = broken ? 0.27f : boss.State == EnemyState.Strike ? 0.18f : 0f;
        Vector2 Pose(Vector2 point)
            => origin + (point * new Vector2(Facing, 1f) * ArmorScale).Rotated(Facing * lean);
        void Facet(Color color, params Vector2[] points)
            => GeometricDraw.FillPolygon(this, GeometricDraw.TransformPoints(
                points, origin, Facing * ArmorScale, ArmorScale, Facing * lean), color);

        DrawRingBlades(boss, broken, bronze, trim);
        DrawWeapon(boss, broken, Pose(new Vector2(17f, -15f)), trim);

        if (broken)
        {
            DrawLine(Pose(new Vector2(-9f, -3f)), new Vector2(-Facing * 29f, 47f), iron, 12f, true);
            DrawLine(Pose(new Vector2(8f, -5f)), new Vector2(Facing * 17f, 32f), bronze, 13f, true);
            DrawLine(new Vector2(Facing * 17f, 32f), new Vector2(Facing * 34f, 47f), iron, 8f, true);
        }
        else
        {
            Facet(iron, new(-12f, 7f), new(1f, 10f), new(-8f, 28f), new(-15f, 34f), new(-21f, 34f));
            Facet(bronze, new(1f, 9f), new(12f, 6f), new(17f, 31f), new(23f, 34f), new(10f, 34f));
        }

        Facet(iron, new(-17f, -25f), new(0f, -30f), new(16f, -23f), new(13f, 6f), new(0f, 14f), new(-11f, 6f));
        Facet(bronze, new(0f, -30f), new(16f, -23f), new(12f, 6f), new(0f, 14f), new(3f, -9f));
        Facet(iron, new(-12f, -26f), new(-26f, -27f), new(-29f, -17f), new(-14f, -12f));
        Facet(trim, new(10f, -25f), new(24f, -27f), new(30f, -16f), new(17f, -15f));
        Facet(iron, new(-10f, -39f), new(-2f, -48f), new(9f, -43f), new(13f, -34f), new(5f, -26f), new(-9f, -31f));
        Facet(bronze, new(-2f, -48f), new(9f, -43f), new(13f, -34f), new(5f, -26f), new(3f, -39f));
        DrawLine(Pose(new Vector2(2f, -36f)), Pose(new Vector2(12f, -35f)), trim, 2.4f, true);

        if (broken || boss.Phase == 2)
        {
            Vector2 chest = Pose(new Vector2(5f, -12f));
            GeometricDraw.Diamond(this, chest, broken ? 10f : 5f, broken ? 14f : 9f, RuinGeometryPalette.BossOverloadFissureGlow);
            GeometricDraw.Diamond(this, chest, broken ? 5f : 2f, broken ? 7f : 5f, core);
            if (!broken)
            {
                DrawLine(Pose(new Vector2(-10f, -21f)), chest, RuinGeometryPalette.BossOverloadFissureGlow, 2f, true);
                DrawLine(chest, Pose(new Vector2(7f, 1f)), core, 2f, true);
            }
        }
    }

    private void DrawRingBlades(TowerAdjudicatorBoss boss, bool broken, Color bronze, Color trim)
    {
        for (int i = 0; i < _ringReleasedAt.Length; i++)
        {
            float sinceRelease = RealElapsedSec - _ringReleasedAt[i];
            float reforge = Mathf.Clamp((sinceRelease - 0.19f) / RingReforgeSeconds, 0f, 1f);
            float expansion = boss.Phase == 2 ? 1.24f : 1f;
            Vector2 hover = HoverOffset(boss, i);
            Vector2 center = hover;
            float rotation = Mathf.Sin(RealElapsedSec * 2f + i) * 0.24f;
            if (broken)
            {
                float fall = _postureBrokeAt is float began ? Mathf.Clamp((RealElapsedSec - began) / 0.38f, 0f, 1f) : 1f;
                center = hover.Lerp(new Vector2(-Facing * (23f + 24f * i), 44f), fall * fall);
                rotation += (i - 1) * fall * 0.95f;
                reforge = 1f;
            }
            else if (sinceRelease < ReleaseTrailSeconds)
            {
                float progress = sinceRelease / ReleaseTrailSeconds;
                Vector2 from = ToLocal(_ringReleaseStarts[i]);
                Vector2 muzzle = ToLocal(_ringReleaseEnds[i]);
                DrawLine(from.Lerp(muzzle, progress), muzzle,
                    RuinGeometryPalette.SlashOuterGold with { A = (1f - progress) * 0.9f },
                    Mathf.Lerp(3.5f, 1f, progress), true);
            }
            float size = reforge * expansion;
            if (size < 0.02f)
                continue;
            Color light = boss.Phase == 2 && !broken ? RuinGeometryPalette.BossOverloadFissureCore : trim;
            DrawBladeRing(this, center, rotation, new Vector2(13f, 20f) * size, bronze, light);
        }
    }

    private Vector2 HoverOffset(TowerAdjudicatorBoss boss, int slot)
    {
        float expansion = boss.Phase == 2 ? 1.24f : 1f;
        float sway = Mathf.Sin(RealElapsedSec * 2.8f + slot * 1.7f) * 6f;
        return new Vector2(-boss.Facing * (36f + slot * 13f) * expansion, -66f + slot * 32f + sway);
    }

    internal static void DrawBladeRing(CanvasItem canvas, Vector2 center, float angle, Vector2 size, Color bronze, Color edge)
    {
        Vector2[] outline = GeometricDraw.TransformPoints(
            new Vector2[] { Vector2.Up, Vector2.Right, Vector2.Down, Vector2.Left },
            center, size.X, size.Y, angle);
        Vector2[] inner = GeometricDraw.TransformPoints(
            new Vector2[] { Vector2.Up, Vector2.Right, Vector2.Down, Vector2.Left },
            center, size.X * 0.50f, size.Y * 0.58f, angle);
        for (int segment = 0; segment < outline.Length; segment++)
        {
            int next = (segment + 1) % outline.Length;
            GeometricDraw.FillPolygon(canvas, new[] { outline[segment], outline[next], inner[next], inner[segment] },
                segment < 2 ? bronze : RuinGeometryPalette.TowerArmorShadow);
        }
        GeometricDraw.StrokePolygon(canvas, outline, edge, 1.5f);
        GeometricDraw.StrokePolygon(canvas, inner, edge with { A = 0.62f }, 1.2f);
    }

    private void DrawWeapon(TowerAdjudicatorBoss boss, bool broken, Vector2 grip, Color trim)
    {
        float angle = broken ? 0.82f : -0.88f;
        if (boss.State == EnemyState.Telegraph)
            angle = Mathf.Lerp(-0.88f, -1.92f, boss.TelegraphProgress);
        if (boss.State == EnemyState.Strike)
            angle = 0.19f;

        Vector2 direction = new(Facing * Mathf.Cos(angle), Mathf.Sin(angle));
        Vector2 normal = new(-direction.Y, direction.X);
        Vector2 heel = grip - direction * 23f;
        Vector2 ricasso = grip + direction * 34f;
        Vector2 shoulder = grip + direction * 52f;
        Vector2 tip = grip + direction * 94f;
        DrawLine(heel, shoulder, RuinGeometryPalette.TowerArmorBronze, 6f, true);
        DrawLine(ricasso - normal * 11f, ricasso + normal * 11f, trim, 4f, true);
        GeometricDraw.FillAndStrokePolygon(this,
            new[] { ricasso, shoulder - normal * 12f, tip, shoulder + normal * 10f },
            RuinGeometryPalette.TowerArmorShadow, trim, 2f);
        GeometricDraw.FillPolygon(this, new[] { shoulder, tip, shoulder + normal * 10f }, RuinGeometryPalette.TowerArmorBronze);
    }

    protected override void DrawTelegraphOrStrike()
    {
        if (BoundEnemy is TowerAdjudicatorBoss { IsTelegraphingGroundShockwave: true } waveBoss)
        {
            Rect2 band = waveBoss.GroundShockwaveWarning;
            band.Position = ToLocal(band.Position);
            Color crimson = RuinGeometryPalette.TelegraphBreakGrab;
            DrawRect(band, crimson with { A = 0.16f + 0.34f * waveBoss.TelegraphProgress });
            DrawRect(band, crimson, false, 2f);
            Vector2 groundTip = new(waveBoss.Facing * 33f, band.End.Y);
            Vector2 tip = groundTip + Vector2.Up * (1f - waveBoss.TelegraphProgress) * 38f;
            DrawLine(tip + Vector2.Up * 84f, tip, crimson, 7f, true);
            return;
        }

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
