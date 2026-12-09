using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Combat;

public partial class TowerShockwave : TowerGroundHazard
{
    public const float Height = 52f;
    public const float Width = 38f;
    private const float Speed = 720f;

    private float _endX;
    private float _damage;
    private bool _contactResolved;

    public Rect2 Footprint => new(-Width * 0.5f, -Height, Width, Height);

    internal void Launch(float endX, float damage)
    {
        _endX = endX;
        _damage = damage;
        AddChild(new TowerShockwaveVisual());
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsActive)
            return;

        float fromX = GlobalPosition.X;
        float toX = Mathf.MoveToward(fromX, _endX, Speed * (float)delta);
        if (!_contactResolved && LiveTarget is { } player)
        {
            Rect2 sweptBounds = new(Mathf.Min(fromX, toX) - Width * 0.5f, GlobalPosition.Y - Height,
                Width + Mathf.Abs(toX - fromX), Height);
            if (sweptBounds.Intersects(player.CombatBodyBounds))
            {
                _contactResolved = true;
                player.TryReceiveEnemyAttack(_damage, BossAttackKind.BreakGrab, out _);
            }
        }

        GlobalPosition = GlobalPosition with { X = toX };
        if (toX == _endX)
            Cancel();
    }
}
