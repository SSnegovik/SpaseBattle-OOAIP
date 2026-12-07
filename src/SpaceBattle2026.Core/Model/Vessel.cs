namespace SpaceBattle2026.Core;

public sealed class Vessel
{
    internal Vessel(int playerId, IntVector position, IntVector velocity, int fuel)
        : this(0, playerId, position, Math.Atan2(velocity.Y, velocity.X), double.Hypot(velocity.X, velocity.Y), fuel)
    {
    }

    internal Vessel(
        int id,
        int playerId,
        IntVector position,
        double direction,
        double speed,
        int fuel,
        int missiles = 0,
        bool isTanker = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fuel);
        ArgumentOutOfRangeException.ThrowIfNegative(missiles);
        Id = id;
        PlayerId = playerId;
        IsTanker = isTanker;
        Item.SetValue(nameof(PlayerId), playerId);
        Position = position;
        Item.SetValue("BaseDirection", direction);
        Item.SetValue("DirectionStep", 0);
        Item.SetValue(nameof(Direction), direction);
        Item.SetValue("Speed", speed);
        Fuel = fuel;
        Missiles = missiles;
    }

    public int Id { get; }
    public int PlayerId { get; }
    public bool IsTanker { get; }
    public bool IsActive { get; internal set; } = true;
    internal IGameItem Item { get; } = new StateBag();

    public IntVector Position
    {
        get => (IntVector)Item.GetValue(nameof(Position));
        internal set => Item.SetValue(nameof(Position), value);
    }

    public double Direction => (double)Item.GetValue(nameof(Direction));

    public IntVector Velocity => VelocityStrategy.Calculate(Item);

    public int Fuel
    {
        get => (int)Item.GetValue(nameof(Fuel));
        internal set => Item.SetValue(nameof(Fuel), value);
    }

    public int Missiles
    {
        get => (int)Item.GetValue(nameof(Missiles));
        internal set => Item.SetValue(nameof(Missiles), value);
    }

    internal VesselSnapshot ToSnapshot() =>
        new(Id, PlayerId, Position, Direction, Velocity, Fuel, Missiles, IsTanker, IsActive);
}
