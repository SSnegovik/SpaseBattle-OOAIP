namespace SpaceBattle2026.Core;

public sealed partial class Combat
{
    private void ConfigureOrderPipeline()
    {
        resolver.Register("Orders.Move", (active, args) => MoveOrder(active, (Vessel)args[0]));
        resolver.Register("Orders.RotateClockwise", (active, args) => RotateOrder(active, (Vessel)args[0], clockwise: true));
        resolver.Register("Orders.RotateCounterClockwise", (active, args) => RotateOrder(active, (Vessel)args[0], clockwise: false));
        resolver.Register("Orders.Fire", (active, args) => FireOrder(active, (Vessel)args[0]));
        resolver.Register("Orders.Refuel", (active, args) => RefuelOrder(active, (Vessel)args[0], (CombatOrder)args[1]));
    }

    private ICommand MoveOrder(MatchScope active, Vessel ship) => new ActionCommand(() =>
    {
        var before = ship.Position;
        active.Resolve<ICommand>("Movement", ship.Item).Execute();
        movedFrom[ship.Id] = before;
        EmitEvent(new CombatEvent(CombatEventKind.ShipPositionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
    });

    private ICommand RotateOrder(MatchScope active, Vessel ship, bool clockwise) => new ActionCommand(() =>
    {
        var rule = clockwise ? "RotateClockwise" : "RotateCounterClockwise";
        active.Resolve<ICommand>(rule, ship.Item).Execute();
        EmitEvent(new CombatEvent(CombatEventKind.ShipDirectionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
    });

    private ICommand FireOrder(MatchScope active, Vessel ship) => new ActionCommand(() =>
    {
        active.Resolve<ICommand>("Fire", ship.Item).Execute();
        var armed = active.Resolve<IArmedObjectAdapterFactory>("IArmedObject.AdapterFactory").Create(ship.Item);
        var launch = armed.PendingMissile;
        var missile = new Missile(nextProjectileId++, launch.OwnerPlayerId, launch.Position, launch.Direction, settings.MissileSpeed);
        projectiles.Add(missile);
        EmitEvent(new CombatEvent(CombatEventKind.RocketFired, ship.PlayerId, ship.Id, ObjectId: missile.Id, Position: missile.Position));
    });

    private ICommand RefuelOrder(MatchScope active, Vessel ship, CombatOrder order) => new ActionCommand(() =>
    {
        if (!settings.RefuelEnabled)
            throw new RefuelDisabledException();

        if (!TryPickTanker(order, ship, out var tanker))
            throw new TankerUnavailableException();

        var fuelBefore = ship.Fuel;
        active.Register("FuelTransferRequest", (_, _) => new FuelTransferRequest(order.TransferAmount));
        active.Resolve<ICommand>("Commands.TransferFuel", ship.Item, tanker.Item).Execute();
        var moved = ship.Fuel - fuelBefore;
        EmitEvent(new CombatEvent(CombatEventKind.FuelTransferred, ship.PlayerId, ship.Id, tanker.Id, Amount: moved));
    });

    private bool TryPickTanker(CombatOrder order, Vessel ship, out Vessel tanker)
    {
        tanker = null!;
        if (order.TankerShipId == ship.Id
            || !vesselsById.TryGetValue(order.TankerShipId, out var candidate)
            || candidate.PlayerId != order.PlayerId
            || !candidate.IsActive
            || !candidate.IsTanker)
            return false;

        tanker = candidate;
        return true;
    }

    private void ConfigureCollisionPipeline(CombatSettings battleConfig)
    {
        resolver.Register("Collisions.Vessel.Destroy", (_, args) =>
            new DestroyCollidingShipsCommand((IReadOnlyList<Vessel>)args[0], DeactivateVessel, EmitEvent));

        resolver.Register("Collisions.Vessel.Bounce", (active, args) =>
            new BounceCollidingShipsCommand(
                (IReadOnlyList<Vessel>)args[0],
                vesselsById.Values.Where(ship => ship.IsActive).ToArray(),
                arena,
                active,
                rotationPlan,
                EmitEvent));

        if (battleConfig.CollisionStrategies is null)
            return;

        foreach (var (key, factory) in battleConfig.CollisionStrategies)
            resolver.Register(key, (_, args) => factory((IReadOnlyList<Vessel>)args[0]));
    }

    private Vessel CreateSeededVessel(VesselSeed spawn)
    {
        if (!arena.Contains(spawn.Position.X, spawn.Position.Y))
            throw new ArgumentOutOfRangeException(nameof(spawn), "Vessel spawn position is outside the battlefield.");

        var speed = spawn.Speed ?? settings.VesselSpeed;
        ArgumentOutOfRangeException.ThrowIfNegative(speed, nameof(spawn));

        var ship = new Vessel(spawn.VesselId, spawn.PlayerId, spawn.Position, spawn.Direction, speed, spawn.Fuel, spawn.Missiles, spawn.IsTanker);
        vesselsById.Add(spawn.VesselId, ship);
        return ship;
    }
}
