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
    private BossAttackDefinition _attack;
    private bool _contactResolved;

    public Rect2 Footprint => new(-Width * 0.5f, -Height, Width, Height);
    public float TravelDirection => Mathf.Sign(_endX - GlobalPosition.X);

    internal void Launch(float endX, BossAttackDefinition attack)
    {
        _endX = endX;
        _attack = attack;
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
            Rect2 sweptBounds = Footprint;
            sweptBounds.Position += new Vector2(Mathf.Min(fromX, toX), GlobalPosition.Y);
            sweptBounds.Size += new Vector2(Mathf.Abs(toX - fromX), 0f);
            if (sweptBounds.Intersects(player.CombatBodyBounds))
            {
                _contactResolved = true;
                player.TryReceiveEnemyAttack(_attack, out _);
            }
        }

        GlobalPosition = GlobalPosition with { X = toX };
        if (toX == _endX)
            Cancel();
    }
}
