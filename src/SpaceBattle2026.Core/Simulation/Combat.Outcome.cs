namespace SpaceBattle2026.Core;

public sealed partial class Combat
{
    private void DeactivateVessel(Vessel ship)
    {
        ship.IsActive = false;
        EmitEvent(new CombatEvent(CombatEventKind.ShipDisabled, ship.PlayerId, ship.Id, Position: ship.Position));
    }

    private void EvaluateOutcome()
    {
        var allPlayers = new HashSet<int>();
        foreach (var ship in vesselsById.Values)
            allPlayers.Add(ship.PlayerId);

        if (allPlayers.Count < 2)
            return;

        var stillFighting = new HashSet<int>();
        foreach (var ship in vesselsById.Values)
        {
            if (ship.IsActive)
                stillFighting.Add(ship.PlayerId);
        }

        switch (stillFighting.Count)
        {
            case 1:
                Status = CombatStatus.Won;
                WinnerPlayerId = stillFighting.First();
                EmitEvent(new CombatEvent(CombatEventKind.WinnerDetermined, PlayerId: WinnerPlayerId));
                break;
            case 0:
                Status = CombatStatus.Draw;
                EmitEvent(new CombatEvent(CombatEventKind.BattleDrawn));
                break;
        }
    }

    private OrderOutcome DeclineOrder(CombatOrder order, OrderResult reason)
    {
        EmitEvent(new CombatEvent(CombatEventKind.OrderRejected, order.PlayerId, order.VesselId, RejectionReason: reason));
        return new OrderOutcome(order, reason);
    }

    private void EmitEvent(CombatEvent battleEvent)
    {
        eventLog.Add(battleEvent);
        EventRecorded?.Invoke(battleEvent);
    }

    private static void EnsureSettingsValid(CombatSettings settings, Arena arena)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.VesselSpeed, nameof(settings.VesselSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.MissileSpeed, nameof(settings.MissileSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.AsteroidSpeed, nameof(settings.AsteroidSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.RotationStepRadians, nameof(settings.RotationStepRadians));

        if (settings.MissileAmmoCost is int ammoCost)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ammoCost, nameof(settings.MissileAmmoCost));

        if (settings.RefuelEnabled)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(settings.MaxFuelTransfer, nameof(settings.MaxFuelTransfer));

        if (settings.AsteroidSpawnPeriod is int period)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period, nameof(settings.AsteroidSpawnPeriod));
            if (settings.AsteroidSeeds.Count == 0)
                throw new ArgumentException("Asteroid spawns are required when periodic spawning is enabled.", nameof(settings));

            foreach (var spawn in settings.AsteroidSeeds)
            {
                if (!arena.Contains(spawn.Position.X, spawn.Position.Y))
                    throw new ArgumentOutOfRangeException(nameof(settings), "Asteroid spawn position is outside the battlefield.");
            }
        }
    }
}

public readonly record struct MovementOrder(int PlayerId, int VesselId);

public enum OrderResult
{
    Executed,
    ShipNotFound,
    ShipNotOwnedByPlayer,
    InsufficientFuel,
    OutsideBattlefield,
    ShipDisabled,
    BattleFinished,
    InsufficientRockets,
    RefuelDisabled,
    TankerUnavailable,
    InvalidRefuelAmount
}
