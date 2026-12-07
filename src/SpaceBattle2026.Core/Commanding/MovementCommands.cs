using SpaceBattle2026.Core;

[assembly: Dependency(typeof(IMovingObject), nameof(IMovingObject.Velocity), typeof(VelocityStrategy))]

namespace SpaceBattle2026.Core;

[GenerateAdapter]
public interface IMovingObject
{
    IntVector Position { get; set; }

    [Computed]
    IntVector Velocity { get; }
}

public interface IMovingObjectAdapterFactory
{
    IMovingObject Create(IGameItem item);
}

[GenerateAdapter]
public interface IFuelTank
{
    int Fuel { get; set; }
}

internal readonly record struct MovementFuelCost(int Amount);

internal readonly record struct FuelTransferRequest(int Amount);

internal readonly record struct FuelTransferLimit(int MaxAmount);

[GenerateCommand]
internal sealed class Move(IMovingObject target) : ICommand
{
    public void Execute()
    {
        var current = target.Position;
        var delta = target.Velocity;

        try
        {
            var next = new IntVector(checked(current.X + delta.X), checked(current.Y + delta.Y));
            target.Position = next;
        }
        catch (OverflowException)
        {
            throw new OutsideBattlefieldException();
        }
    }
}

[GenerateCommand]
internal sealed class CheckFuel(IFuelTank target, MovementFuelCost cost) : ICommand
{
    public void Execute()
    {
        var deficit = cost.Amount - target.Fuel;
        if (deficit > 0)
            throw new InsufficientFuelException();
    }
}

[GenerateCommand]
internal sealed class BurnFuel(IFuelTank target, MovementFuelCost cost) : ICommand
{
    public void Execute()
    {
        var remaining = target.Fuel - cost.Amount;
        if (remaining < 0)
            throw new InsufficientFuelException();

        target.Fuel = remaining;
    }
}

[GenerateCommand]
internal sealed class TransferFuel(
    IFuelTank receiver,
    IFuelTank tanker,
    FuelTransferRequest request,
    FuelTransferLimit limit) : ICommand
{
    public void Execute()
    {
        if (request.Amount < 1)
            throw new InvalidRefuelAmountException();

        var stock = tanker.Fuel;
        if (stock < 1)
            throw new InsufficientFuelException();

        var allowance = Math.Min(request.Amount, limit.MaxAmount);
        var moved = Math.Min(allowance, stock);
        tanker.Fuel = stock - moved;
        receiver.Fuel += moved;
    }
}

internal abstract class OrderRejectedException(OrderResult reason, string message) : Exception(message)
{
    public OrderResult Reason { get; } = reason;
}

internal sealed class InsufficientFuelException()
    : OrderRejectedException(OrderResult.InsufficientFuel, "The ship has insufficient fuel.");

internal sealed class OutsideBattlefieldException()
    : OrderRejectedException(OrderResult.OutsideBattlefield, "The destination is outside the battlefield.");
