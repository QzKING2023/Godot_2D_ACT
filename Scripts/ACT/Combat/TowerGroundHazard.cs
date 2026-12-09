using ACTSpike.ACT.Player;
using Godot;

namespace ACTSpike.ACT.Combat;

public abstract partial class TowerGroundHazard : Node2D
{
    internal PlayerController? Target { get; set; }
    public bool IsActive { get; private set; } = true;

    public void Cancel()
    {
        if (!IsActive)
            return;
        IsActive = false;
        Hide();
        SetPhysicsProcess(false);
        QueueFree();
    }

    protected PlayerController? LiveTarget =>
        Target is { } player && IsInstanceValid(player) && player.IsInsideTree() && !player.IsDown ? player : null;
}
