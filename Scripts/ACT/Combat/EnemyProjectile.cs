using System;
using System.Collections.Generic;
using ACTSpike.ACT.Enemy;
using ACTSpike.ACT.Player;
using ACTSpike.ACT.Visual;
using Godot;

namespace ACTSpike.ACT.Combat;

public enum ProjectileFaction
{
    Enemy,
    PlayerReflected
}

/// <summary>
/// Physical geometric projectile fired by「远程射手」.
/// Driven strictly by Godot physics steps (naturally scaling with Engine.TimeScale / 时缓视觉场).
/// Enemy faction collides only with PlayerController and world static geometry (never allies).
/// Perfect block flips the projectile to sword-gold PlayerReflected faction aimed back at the
/// original shooter and deals 2 damage (bypassing frontal shields) to the first living enemy hit.
/// Visual rendering lives in the dedicated EnemyProjectileVisual child node.
/// </summary>
public partial class EnemyProjectile : Node2D
{
    public const string GroupName = "enemy_projectiles";
    public const float DefaultEnemySpeed = 520f;
    public const float DefaultReflectedSpeed = 920f;
    public const float DefaultEnemyDamage = 15f;
    public const float DefaultReflectedDamage = 2f;
    public const float DefaultMaxRange = 1400f;
    public const float HitRadius = 8f;

    private static readonly CircleShape2D SharedSweepShape = new() { Radius = HitRadius };

    private readonly HashSet<ulong> _dodgedPlayerIds = new();
    private PhysicsRayQueryParameters2D? _rayQuery;
    private PhysicsShapeQueryParameters2D? _shapeQuery;
    private Godot.Collections.Array<Rid>? _excludeRids;
    private bool _rayHasExcludes;
    private float _distanceTraveled;

    public ProjectileFaction Faction { get; private set; } = ProjectileFaction.Enemy;
    public Vector2 Direction { get; private set; } = Vector2.Left;
    public float Speed { get; private set; } = DefaultEnemySpeed;
    public float Damage { get; private set; } = DefaultEnemyDamage;
    public float ReflectedDamage { get; set; } = DefaultReflectedDamage;
    public float ReflectedSpeed { get; set; } = DefaultReflectedSpeed;
    public float MaxRange { get; set; } = DefaultMaxRange;
    public EnemyController? SourceEnemy { get; private set; }
    private string _attackName = "远程弹丸";
    public bool IsConsumed { get; private set; }
    public EnemyProjectileVisual? Visual { get; private set; }

    public void Initialize(
        Vector2 origin,
        Vector2 direction,
        float speed,
        float damage,
        EnemyController? sourceEnemy = null)
    {
        GlobalPosition = origin;
        Direction = direction.LengthSquared() > 0.0001f ? direction.Normalized() : Vector2.Left;
        Speed = Mathf.Max(1f, speed);
        Damage = Mathf.Max(0f, damage);
        SourceEnemy = sourceEnemy;
        _attackName = sourceEnemy?.CurrentAttack.Name ?? "远程弹丸";
        Faction = ProjectileFaction.Enemy;
        IsConsumed = false;
        _distanceTraveled = 0f;
        _dodgedPlayerIds.Clear();
        Rotation = Direction.Angle();
        Visual?.QueueRedraw();
    }

    public override void _Ready()
    {
        ZIndex = 6;

        Visual = new EnemyProjectileVisual { Name = "Visual" };
        AddChild(Visual);
        Visual.Bind(this);

        AddToGroup(GroupName);
        Rotation = Direction.Angle();
    }

    public override void _PhysicsProcess(double delta)
    {
        if (IsConsumed)
            return;

        float dt = (float)delta;
        if (dt <= 0f)
            return;

        StepFlight(dt);
    }

    public override void _ExitTree()
    {
        IsConsumed = true;
        if (IsInGroup(GroupName))
            RemoveFromGroup(GroupName);
        DisposeQueryObjects();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            DisposeQueryObjects();
        base.Dispose(disposing);
    }

    private void EnsureQueryObjects()
    {
        _excludeRids ??= new Godot.Collections.Array<Rid>();
        _rayQuery ??= new PhysicsRayQueryParameters2D
        {
            CollideWithBodies = true,
            HitFromInside = true
        };
        _shapeQuery ??= new PhysicsShapeQueryParameters2D
        {
            Shape = SharedSweepShape,
            CollideWithBodies = true
        };
    }

    private void DisposeQueryObjects()
    {
        if (_shapeQuery is not null)
        {
            _shapeQuery.Dispose();
            _shapeQuery = null;
        }
        if (_rayQuery is not null)
        {
            _rayQuery.Dispose();
            _rayQuery = null;
        }
        if (_excludeRids is not null)
        {
            _excludeRids.Clear();
            _excludeRids = null;
        }
        _rayHasExcludes = false;
    }

    /// <summary>Counts active (non-consumed) projectiles under <paramref name="scope"/>.</summary>
    public static int CountActiveIn(Node? scope)
    {
        if (scope is null || !GodotObject.IsInstanceValid(scope))
            return 0;

        int count = 0;
        CountRecursive(scope, ref count);
        return count;
    }

    /// <summary>Cleanly removes and frees all active projectiles under <paramref name="scope"/>.</summary>
    public static void ClearAll(Node? scope)
    {
        if (scope is null || !GodotObject.IsInstanceValid(scope))
            return;

        var found = new List<EnemyProjectile>();
        CollectRecursive(scope, found);
        for (int i = 0; i < found.Count; i++)
            found[i].Consume();
    }

    private static void CountRecursive(Node node, ref int count)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is EnemyProjectile proj && GodotObject.IsInstanceValid(proj) && !proj.IsConsumed && !proj.IsQueuedForDeletion())
                count++;
            else if (child.GetChildCount() > 0)
                CountRecursive(child, ref count);
        }
    }

    private static void CollectRecursive(Node node, List<EnemyProjectile> results)
    {
        foreach (Node child in node.GetChildren())
        {
            if (child is EnemyProjectile proj && GodotObject.IsInstanceValid(proj))
                results.Add(proj);
            else if (child.GetChildCount() > 0)
                CollectRecursive(child, results);
        }
    }

    private void StepFlight(float dt)
    {
        Vector2 from = GlobalPosition;
        Vector2 displacement = Direction * (Speed * dt);
        Vector2 to = from + displacement;
        _distanceTraveled += displacement.Length();

        World2D? world = GetWorld2D();
        if (world is null)
        {
            GlobalPosition = to;
            if (_distanceTraveled >= MaxRange)
                Consume();
            return;
        }

        PhysicsDirectSpaceState2D space = world.DirectSpaceState;

        bool hitWall = TryRaycastWorldWall(space, from, to + Direction * HitRadius, out Vector2 wallPos);
        Vector2 segmentEnd = hitWall ? wallPos : to;

        if (Faction == ProjectileFaction.Enemy)
        {
            if (TryFindPlayerHit(space, from, segmentEnd, out PlayerController? player, out Vector2 hitPos) && player is not null)
            {
                GlobalPosition = hitPos;
                HandlePlayerContact(player);
                if (IsConsumed || Faction == ProjectileFaction.PlayerReflected)
                    return;
            }
        }
        else
        {
            if (TryFindEnemyHit(space, from, segmentEnd, out EnemyController? enemy, out Vector2 hitPos) && enemy is not null)
            {
                GlobalPosition = hitPos;
                HandleReflectedEnemyContact(enemy, from);
                if (IsConsumed)
                    return;
            }
        }

        if (hitWall)
        {
            GlobalPosition = wallPos;
            Consume();
            return;
        }

        GlobalPosition = to;
        if (_distanceTraveled >= MaxRange)
            Consume();
    }

    private bool TryRaycastWorldWall(PhysicsDirectSpaceState2D space, Vector2 from, Vector2 to, out Vector2 hitPos)
    {
        EnsureQueryObjects();
        if (_rayHasExcludes)
        {
            _excludeRids!.Clear();
            _rayQuery!.Exclude = _excludeRids;
            _rayHasExcludes = false;
        }

        _rayQuery!.From = from;
        _rayQuery.To = to;
        _rayQuery.CollisionMask = CombatCollisionMasks.WorldGeometry;
        _rayQuery.CollideWithBodies = true;
        _rayQuery.CollideWithAreas = false;
        _rayQuery.HitFromInside = true;
        Godot.Collections.Dictionary hit = space.IntersectRay(_rayQuery);
        if (hit.Count > 0 && hit.ContainsKey("position"))
        {
            hitPos = hit["position"].AsVector2();
            return true;
        }

        hitPos = to;
        return false;
    }

    private bool TryFindPlayerHit(
        PhysicsDirectSpaceState2D space,
        Vector2 from,
        Vector2 to,
        out PlayerController? player,
        out Vector2 hitPos)
    {
        return TrySweepTarget(
            space,
            from,
            to,
            collisionMask: CombatCollisionMasks.ActorBody,
            collideWithAreas: false,
            maxRayAttempts: 8,
            matchCollider: ExtractEligiblePlayer,
            out player,
            out hitPos);
    }

    private bool TryFindEnemyHit(
        PhysicsDirectSpaceState2D space,
        Vector2 from,
        Vector2 to,
        out EnemyController? enemy,
        out Vector2 hitPos)
    {
        return TrySweepTarget(
            space,
            from,
            to,
            collisionMask: CombatCollisionMasks.ReflectedEnemyQuery,
            collideWithAreas: true,
            maxRayAttempts: 12,
            matchCollider: ExtractLivingEnemy,
            out enemy,
            out hitPos);
    }

    private bool TrySweepTarget<TTarget>(
        PhysicsDirectSpaceState2D space,
        Vector2 from,
        Vector2 to,
        uint collisionMask,
        bool collideWithAreas,
        int maxRayAttempts,
        Func<GodotObject?, TTarget?> matchCollider,
        out TTarget? target,
        out Vector2 hitPos)
        where TTarget : class
    {
        EnsureQueryObjects();
        if (_rayHasExcludes)
        {
            _excludeRids!.Clear();
            _rayQuery!.Exclude = _excludeRids;
            _rayHasExcludes = false;
        }

        Vector2 rayEnd = to + Direction * HitRadius;
        _rayQuery!.From = from;
        _rayQuery.To = rayEnd;
        _rayQuery.CollisionMask = collisionMask;
        _rayQuery.CollideWithBodies = true;
        _rayQuery.CollideWithAreas = collideWithAreas;
        _rayQuery.HitFromInside = true;

        for (int attempt = 0; attempt < maxRayAttempts; attempt++)
        {
            Godot.Collections.Dictionary hit = space.IntersectRay(_rayQuery);
            if (hit.Count == 0)
                break;

            TTarget? candidate = matchCollider(hit["collider"].AsGodotObject());
            if (candidate is not null)
            {
                target = candidate;
                hitPos = hit["position"].AsVector2();
                return true;
            }

            if (hit.ContainsKey("rid"))
            {
                _excludeRids!.Add(hit["rid"].AsRid());
                _rayQuery.Exclude = _excludeRids;
                _rayHasExcludes = true;
            }
            else
            {
                break;
            }
        }

        // Shape overlap check at segment end to catch vertical grazes within HitRadius
        _shapeQuery!.Shape = SharedSweepShape;
        _shapeQuery.Transform = new Transform2D(0f, to);
        _shapeQuery.CollisionMask = collisionMask;
        _shapeQuery.CollideWithBodies = true;
        _shapeQuery.CollideWithAreas = collideWithAreas;
        Godot.Collections.Array<Godot.Collections.Dictionary> overlaps = space.IntersectShape(_shapeQuery, 8);
        for (int i = 0; i < overlaps.Count; i++)
        {
            TTarget? candidate = matchCollider(overlaps[i]["collider"].AsGodotObject());
            if (candidate is not null)
            {
                target = candidate;
                hitPos = to;
                return true;
            }
        }

        target = null;
        hitPos = to;
        return false;
    }

    private PlayerController? ExtractEligiblePlayer(GodotObject? collider)
    {
        if (collider is PlayerController candidate && !_dodgedPlayerIds.Contains(candidate.GetInstanceId()))
            return candidate;
        return null;
    }

    private static EnemyController? ExtractLivingEnemy(GodotObject? collider)
    {
        EnemyController? enemy = collider as EnemyController;
        if (enemy is null && collider is Area2D area)
            enemy = area.GetParent() as EnemyController;

        if (enemy is null || !GodotObject.IsInstanceValid(enemy) || enemy.IsDefeated)
            return null;

        return enemy;
    }

    private void HandlePlayerContact(PlayerController player)
    {
        player.TryReceiveEnemyAttack(Damage, BossAttackKind.Normal, AttackDeliveryKind.Projectile, out AttackResolution resolution, _attackName);

        switch (resolution.Result)
        {
            case DefenseResult.PerfectBlocked when resolution.ProjectileReflected:
                ReflectTowardSource();
                break;
            case DefenseResult.PerfectDodged:
            case DefenseResult.Dodged:
            case DefenseResult.Invulnerable:
                _dodgedPlayerIds.Add(player.GetInstanceId());
                break;
            default:
                Consume();
                break;
        }
    }

    private void ReflectTowardSource()
    {
        Faction = ProjectileFaction.PlayerReflected;
        Speed = ReflectedSpeed;
        Damage = ReflectedDamage;
        _distanceTraveled = 0f;
        _dodgedPlayerIds.Clear();

        if (SourceEnemy is not null &&
            GodotObject.IsInstanceValid(SourceEnemy) &&
            !SourceEnemy.IsDefeated)
        {
            Vector2 toSource = SourceEnemy.GlobalPosition - GlobalPosition;
            Direction = toSource.LengthSquared() > 1f ? toSource.Normalized() : -Direction;
        }
        else
        {
            Direction = -Direction;
        }

        Rotation = Direction.Angle();
        Visual?.QueueRedraw();
    }

    private void HandleReflectedEnemyContact(EnemyController enemy, Vector2 attackOrigin)
    {
        var hit = new EnemyHitContext(
            Damage: ReflectedDamage,
            AttackerOrigin: attackOrigin,
            MotionDirection: Direction,
            IsDirectionalSkill: false,
            CrossedTargetCenterline: false,
            BypassFrontalDefense: true,
            IsReflectedProjectile: true);

        EnemyHitOutcome outcome = enemy.TakeHit(hit);
        if (outcome != EnemyHitOutcome.Ignored || enemy.IsInvulnerable)
            Consume();
    }

    public void Consume()
    {
        if (IsConsumed)
            return;

        IsConsumed = true;
        Visible = false;
        if (IsInGroup(GroupName))
            RemoveFromGroup(GroupName);
        QueueFree();
    }
}
