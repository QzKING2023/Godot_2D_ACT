using System;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Combat;

public partial class TowerJudgmentRing : TowerGroundHazard
{
    private Func<ulong> _readClock = () => CombatClock.WorldNowMsec;
    private ulong _detonatesAt;
    private ulong _fuseMsec;
    private BossAttackDefinition _attack;

    public float Radius { get; private set; }
    public float FuseRemaining => _fuseMsec == 0
        ? 0f : Mathf.Clamp(((long)_detonatesAt - (long)_readClock()) / (float)_fuseMsec, 0f, 1f);

    internal void Arm(BossAttackDefinition attack, ulong fuseMsec, Func<ulong> readClock)
    {
        Radius = attack.HazardRadius;
        _attack = attack;
        _readClock = readClock;
        _fuseMsec = fuseMsec;
        _detonatesAt = _readClock() + _fuseMsec;
        AddChild(new TowerJudgmentRingVisual());
    }

    public override void _PhysicsProcess(double delta)
    {
        if (!IsActive || _readClock() < _detonatesAt)
            return;

        Cancel();
        if (LiveTarget is not { } player)
            return;

        Rect2 body = player.CombatBodyBounds;
        Vector2 closest = GlobalPosition.Clamp(body.Position, body.End);
        if (closest.DistanceSquaredTo(GlobalPosition) <= Radius * Radius)
            player.TryReceiveEnemyAttack(_attack, out _);
    }
}
