namespace SpaceBattle2026.Core;

[GenerateAdapter]
public interface IRotatableObject
{
    double BaseDirection { get; }
    int DirectionStep { get; set; }
    double Direction { get; set; }
}

[GenerateCommand]
internal sealed class RotateClockwise(IRotatableObject target, RotationSettings settings) : ICommand
{
    public void Execute()
    {
        var step = settings.AdvanceStep(target.DirectionStep, -1);
        target.Direction = settings.ComputeAngle(target.BaseDirection, step);
        target.DirectionStep = step;
    }
}

[GenerateCommand]
internal sealed class RotateCounterClockwise(IRotatableObject target, RotationSettings settings) : ICommand
{
    public void Execute()
    {
        var step = settings.AdvanceStep(target.DirectionStep, 1);
        target.Direction = settings.ComputeAngle(target.BaseDirection, step);
        target.DirectionStep = step;
    }
}

public readonly record struct PendingMissile(int OwnerPlayerId, IntVector Position, double Direction);

[GenerateAdapter]
public interface IArmedObject
{
    int PlayerId { get; }
    IntVector Position { get; }
    double Direction { get; }
    PendingMissile PendingMissile { get; set; }
}

[GenerateCommand]
internal sealed class LaunchMissile(IArmedObject shooter) : ICommand
{
    public void Execute()
    {
        var launch = new PendingMissile(shooter.PlayerId, shooter.Position, shooter.Direction);
        shooter.PendingMissile = launch;
    }
}

[GenerateAdapter]
public interface IRocketMagazine
{
    int Missiles { get; set; }
}

internal readonly record struct MissileAmmoCost(int Amount);

[GenerateCommand]
internal sealed class ConsumeMissile(IRocketMagazine target, MissileAmmoCost cost) : ICommand
{
    public void Execute()
    {
        var remaining = target.Missiles - cost.Amount;
        if (remaining < 0)
            throw new InsufficientMissilesException();

        target.Missiles = remaining;
    }
}

internal sealed class InsufficientMissilesException()
    : OrderRejectedException(OrderResult.InsufficientRockets, "The ship has no missiles remaining.");

internal sealed class InvalidRefuelAmountException()
    : OrderRejectedException(OrderResult.InvalidRefuelAmount, "The fuel transfer amount must be positive.");

internal sealed class RefuelDisabledException()
    : OrderRejectedException(OrderResult.RefuelDisabled, "Refueling is disabled in this match.");

internal sealed class TankerUnavailableException()
    : OrderRejectedException(OrderResult.TankerUnavailable, "The requested tanker ship is unavailable.");
