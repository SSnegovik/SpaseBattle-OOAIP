namespace SpaceBattle2026.Core;

public enum CombatStatus
{
    InProgress,
    Won,
    Draw
}

public sealed class Missile
{
    internal Missile(int id, int ownerPlayerId, IntVector position, double direction, double speed)
    {
        Id = id;
        OwnerPlayerId = ownerPlayerId;
        Item.SetValue("Position", position);
        Item.SetValue("Direction", direction);
        Item.SetValue("Speed", speed);
    }

    public int Id { get; }
    public int OwnerPlayerId { get; }
    internal IGameItem Item { get; } = new StateBag();
    public IntVector Position => (IntVector)Item.GetValue("Position");
    public double Direction => (double)Item.GetValue("Direction");
    public IntVector Velocity => VelocityStrategy.Calculate(Item);

    internal ProjectileSnapshot ToSnapshot() => new(Id, OwnerPlayerId, Position, Direction, Velocity);
}

public sealed class Asteroid
{
    internal Asteroid(int id, IntVector position, double direction, double speed)
    {
        Id = id;
        Item.SetValue("Position", position);
        Item.SetValue("Direction", direction);
        Item.SetValue("Speed", speed);
    }

    public int Id { get; }
    internal IGameItem Item { get; } = new StateBag();
    public IntVector Position => (IntVector)Item.GetValue("Position");
    public double Direction => (double)Item.GetValue("Direction");
    public IntVector Velocity => VelocityStrategy.Calculate(Item);

    internal AsteroidSnapshot ToSnapshot() => new(Id, Position, Direction, Velocity);
}

public sealed record VesselSnapshot(
    int VesselId,
    int PlayerId,
    IntVector Position,
    double Direction,
    IntVector Velocity,
    int Fuel,
    int Missiles,
    bool IsTanker,
    bool IsActive);

public sealed record ProjectileSnapshot(
    int Id,
    int OwnerPlayerId,
    IntVector Position,
    double Direction,
    IntVector Velocity);

public sealed record AsteroidSnapshot(
    int Id,
    IntVector Position,
    double Direction,
    IntVector Velocity);

public sealed record CombatSnapshot(
    int Width,
    int Height,
    int Step,
    CombatStatus Status,
    int? WinnerPlayerId,
    IReadOnlyList<VesselSnapshot> Vessels,
    IReadOnlyList<ProjectileSnapshot> Missiles,
    IReadOnlyList<AsteroidSnapshot> Meteorites);

public readonly record struct StepResult(int Step, CombatStatus Status, int? WinnerPlayerId);
