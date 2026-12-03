namespace SpaceBattle2026.Core;

public sealed class Combat
{
    private readonly CombatSettings config;
    private readonly Arena field;
    private readonly MatchScope scope;
    private readonly RotationSettings rotation;
    private readonly Dictionary<int, Vessel> ships = new();
    private readonly List<Missile> missiles = [];
    private readonly List<Asteroid> meteorites = [];
    private readonly Queue<CombatOrder> orders = new();
    private readonly List<CombatEvent> events = [];
    private int step;
    private int nextObjectId = 1;
    private int meteoriteSpawnIndex;

    public Combat(int width, int height, int? movementFuelCost = null, string? movementJson = null)
        : this(new CombatSettings
        {
            Width = width,
            Height = height,
            MovementFuelCost = movementFuelCost,
            MovementJson = movementJson
        })
    {
    }

    public Combat(CombatSettings config)
    {
        ArgumentNullException.ThrowIfNull(config);
        this.config = config;
        field = new Arena(config.Width, config.Height);
        ValidateConfig(config, field);
        rotation = RotationSettings.FromStep(config.RotationStepRadians);
        scope = new MatchScope(config, field);

        RegisterOrderHandlers();
        RegisterCollisionHandlers(config);
        scope.LoadCollisionRule(config);

        foreach (var spawn in config.InitialVessels)
            AddConfiguredShip(spawn);

        RecordEvent(new CombatEvent(CombatEventKind.BattleObjectsCreated));
        RecordEvent(new CombatEvent(CombatEventKind.BattleStarted));
    }

    public CombatStatus Status { get; private set; } = CombatStatus.InProgress;
    public int? WinnerPlayerId { get; private set; }
    public int Step => step;
    public IReadOnlyList<CombatEvent> Events => events;
    public event Action<CombatEvent>? EventRecorded;

    public Vessel AddShip(int shipId, int playerId, IntVector position, IntVector velocity, int fuel)
    {
        if (!field.Contains(position.X, position.Y))
            throw new ArgumentOutOfRangeException(nameof(position));

        var ship = new Vessel(shipId, playerId, position, Math.Atan2(velocity.Y, velocity.X), double.Hypot(velocity.X, velocity.Y), fuel);
        ships.Add(shipId, ship);
        return ship;
    }

    public CombatSnapshot GetSnapshot() => new(
        config.Width,
        config.Height,
        step,
        Status,
        WinnerPlayerId,
        ships.Values.Select(ship => ship.ToSnapshot()).ToArray(),
        missiles.Select(missile => missile.ToSnapshot()).ToArray(),
        meteorites.Select(meteorite => meteorite.ToSnapshot()).ToArray());

    public void Submit(MovementOrder order) => Submit(CombatOrder.Move(order.PlayerId, order.VesselId));

    public void Submit(CombatOrder order)
    {
        orders.Enqueue(order);
        RecordEvent(new CombatEvent(CombatEventKind.OrderReceived, order.PlayerId, order.VesselId));
    }

    public (MovementOrder Order, OrderResult Result)? ProcessNextOrder() =>
        ProcessNextCommand() is { } outcome
            ? (new MovementOrder(outcome.Order.PlayerId, outcome.Order.VesselId), outcome.Result)
            : null;

    public OrderOutcome? ProcessNextCommand()
    {
        if (!orders.TryDequeue(out var order))
            return null;

        if (Status != CombatStatus.InProgress)
            return Reject(order, OrderResult.BattleFinished);

        if (!ships.TryGetValue(order.VesselId, out var ship))
            return Reject(order, OrderResult.ShipNotFound);

        if (ship.PlayerId != order.PlayerId)
            return Reject(order, OrderResult.ShipNotOwnedByPlayer);

        if (!ship.IsActive)
            return Reject(order, OrderResult.ShipDisabled);

        try
        {
            scope.Resolve<ICommand>($"Orders.{order.Kind}", ship, order).Execute();
            return new OrderOutcome(order, OrderResult.Executed);
        }
        catch (OrderRejectedException error)
        {
            return Reject(order, error.Reason);
        }
    }

    public StepResult AdvanceStep()
    {
        if (Status != CombatStatus.InProgress)
            return new StepResult(step, Status, WinnerPlayerId);

        step++;
        AdvanceMeteorites();
        SpawnPeriodicMeteorite();
        AdvanceRockets();
        ResolveShipCollisions();
        DetermineOutcome();
        return new StepResult(step, Status, WinnerPlayerId);
    }

    private void RegisterOrderHandlers()
    {
        scope.Register("Orders.Move", (active, args) => new ActionCommand(() =>
        {
            var ship = (Vessel)args[0];
            active.Resolve<ICommand>("Movement", ship.Item).Execute();
            RecordEvent(new CombatEvent(CombatEventKind.ShipPositionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
        }));

        scope.Register("Orders.RotateClockwise", (active, args) => new ActionCommand(() =>
        {
            var ship = (Vessel)args[0];
            active.Resolve<ICommand>("RotateClockwise", ship.Item).Execute();
            RecordEvent(new CombatEvent(CombatEventKind.ShipDirectionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
        }));

        scope.Register("Orders.RotateCounterClockwise", (active, args) => new ActionCommand(() =>
        {
            var ship = (Vessel)args[0];
            active.Resolve<ICommand>("RotateCounterClockwise", ship.Item).Execute();
            RecordEvent(new CombatEvent(CombatEventKind.ShipDirectionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
        }));

        scope.Register("Orders.Fire", (active, args) => new ActionCommand(() =>
        {
            var ship = (Vessel)args[0];
            active.Resolve<ICommand>("Fire", ship.Item).Execute();
            var armed = active.Resolve<IArmedObjectAdapterFactory>("IArmedObject.AdapterFactory").Create(ship.Item);
            var pending = armed.PendingMissile;
            var missile = new Missile(nextObjectId++, pending.OwnerPlayerId, pending.Position, pending.Direction, config.MissileSpeed);
            missiles.Add(missile);
            RecordEvent(new CombatEvent(CombatEventKind.RocketFired, ship.PlayerId, ship.Id, ObjectId: missile.Id, Position: missile.Position));
        }));

        scope.Register("Orders.Refuel", (active, args) => new ActionCommand(() =>
        {
            var ship = (Vessel)args[0];
            var order = (CombatOrder)args[1];
            if (!config.RefuelEnabled)
                throw new RefuelDisabledException();

            if (order.TankerShipId == ship.Id
                || !ships.TryGetValue(order.TankerShipId, out var tanker)
                || tanker.PlayerId != order.PlayerId
                || !tanker.IsActive
                || !tanker.IsTanker)
                throw new TankerUnavailableException();

            var fuelBefore = ship.Fuel;
            active.Register("FuelTransferRequest", (_, _) => new FuelTransferRequest(order.TransferAmount));
            active.Resolve<ICommand>("Commands.TransferFuel", ship.Item, tanker.Item).Execute();
            var transferred = ship.Fuel - fuelBefore;
            RecordEvent(new CombatEvent(CombatEventKind.FuelTransferred, ship.PlayerId, ship.Id, tanker.Id, Amount: transferred));
        }));
    }

    private void RegisterCollisionHandlers(CombatSettings battleConfig)
    {
        scope.Register("Collisions.Vessel.Destroy", (_, args) =>
            new DestroyCollidingShipsCommand((IReadOnlyList<Vessel>)args[0], DisableShip, RecordEvent));

        scope.Register("Collisions.Vessel.Bounce", (active, args) =>
            new BounceCollidingShipsCommand(
                (IReadOnlyList<Vessel>)args[0],
                ships.Values.Where(ship => ship.IsActive).ToArray(),
                field,
                active,
                rotation,
                RecordEvent));

        if (battleConfig.CollisionStrategies is not null)
        {
            foreach (var (key, factory) in battleConfig.CollisionStrategies)
                scope.Register(key, (_, args) => factory((IReadOnlyList<Vessel>)args[0]));
        }
    }

    private Vessel AddConfiguredShip(VesselSeed spawn)
    {
        if (!field.Contains(spawn.Position.X, spawn.Position.Y))
            throw new ArgumentOutOfRangeException(nameof(spawn), "Vessel spawn position is outside the battlefield.");

        var speed = spawn.Speed ?? config.VesselSpeed;
        ArgumentOutOfRangeException.ThrowIfNegative(speed, nameof(spawn));

        var ship = new Vessel(spawn.VesselId, spawn.PlayerId, spawn.Position, spawn.Direction, speed, spawn.Fuel, spawn.Missiles, spawn.IsTanker);
        ships.Add(spawn.VesselId, ship);
        return ship;
    }

    private void AdvanceMeteorites()
    {
        for (var i = meteorites.Count - 1; i >= 0; i--)
        {
            var meteorite = meteorites[i];
            var start = meteorite.Position;
            var velocity = meteorite.Velocity;
            try
            {
                scope.Resolve<ICommand>("StraightMove", meteorite.Item).Execute();
                RecordEvent(new CombatEvent(CombatEventKind.MeteoriteMoved, ObjectId: meteorite.Id, Position: meteorite.Position));
            }
            catch (OutsideBattlefieldException)
            {
                meteorites.RemoveAt(i);
            }

            foreach (var cell in EnumerateStepCells(start, velocity))
                HitShipsWithMeteorite(meteorite.Id, cell);
        }
    }

    private void SpawnPeriodicMeteorite()
    {
        if (config.AsteroidSpawnPeriod is not int period || step % period != 0)
            return;

        var spawn = config.AsteroidSeeds[meteoriteSpawnIndex % config.AsteroidSeeds.Count];
        meteoriteSpawnIndex++;
        var meteorite = new Asteroid(nextObjectId++, spawn.Position, spawn.Direction, config.AsteroidSpeed);
        meteorites.Add(meteorite);
        RecordEvent(new CombatEvent(CombatEventKind.MeteoriteSpawned, ObjectId: meteorite.Id, Position: meteorite.Position));
        HitShipsWithMeteorite(meteorite.Id, meteorite.Position);
    }

    private void HitShipsWithMeteorite(int meteoriteId, IntVector cell)
    {
        var hitShips = ships.Values.Where(ship => ship.IsActive && ship.Position == cell).ToArray();
        if (hitShips.Length == 0)
            return;

        RecordEvent(new CombatEvent(CombatEventKind.CollisionDetected, ObjectId: meteoriteId, Position: cell));
        foreach (var ship in hitShips)
            DisableShip(ship);
    }

    private void AdvanceRockets()
    {
        for (var i = missiles.Count - 1; i >= 0; i--)
        {
            var missile = missiles[i];
            var start = missile.Position;
            var velocity = missile.Velocity;
            var hit = false;

            foreach (var cell in EnumerateStepCells(start, velocity))
            {
                var hitShips = ships.Values
                    .Where(ship => ship.IsActive
                        && ship.Position == cell
                        && (config.AllowFriendlyFire || ship.PlayerId != missile.OwnerPlayerId))
                    .ToArray();
                if (hitShips.Length == 0)
                    continue;

                missiles.RemoveAt(i);
                RecordEvent(new CombatEvent(CombatEventKind.CollisionDetected, ObjectId: missile.Id, Position: cell));
                foreach (var ship in hitShips)
                    DisableShip(ship);
                hit = true;
                break;
            }

            if (hit)
                continue;

            try
            {
                scope.Resolve<ICommand>("StraightMove", missile.Item).Execute();
            }
            catch (OutsideBattlefieldException)
            {
                missiles.RemoveAt(i);
            }
        }
    }

    private static IEnumerable<IntVector> EnumerateStepCells(IntVector start, IntVector velocity)
    {
        var steps = Math.Max(Math.Abs(velocity.X), Math.Abs(velocity.Y));
        for (var s = 1; s <= steps; s++)
        {
            var x = start.X + (int)Math.Round(velocity.X * (s / (double)steps));
            var y = start.Y + (int)Math.Round(velocity.Y * (s / (double)steps));
            yield return new IntVector(x, y);
        }
    }

    private void ResolveShipCollisions()
    {
        var collidingGroups = ships.Values
            .Where(ship => ship.IsActive)
            .GroupBy(ship => ship.Position)
            .Where(group => group.Count() > 1)
            .Select(group => group.ToArray())
            .ToArray();

        foreach (var group in collidingGroups)
            scope.Resolve<ICommand>("Collisions.Vessel", (object)group).Execute();
    }

    private void DisableShip(Vessel ship)
    {
        ship.IsActive = false;
        RecordEvent(new CombatEvent(CombatEventKind.ShipDisabled, ship.PlayerId, ship.Id, Position: ship.Position));
    }

    private void DetermineOutcome()
    {
        var totalPlayers = ships.Values.Select(ship => ship.PlayerId).Distinct().Count();
        if (totalPlayers < 2)
            return;

        var survivingPlayers = ships.Values
            .Where(ship => ship.IsActive)
            .Select(ship => ship.PlayerId)
            .Distinct()
            .ToArray();

        if (survivingPlayers.Length == 1)
        {
            Status = CombatStatus.Won;
            WinnerPlayerId = survivingPlayers[0];
            RecordEvent(new CombatEvent(CombatEventKind.WinnerDetermined, PlayerId: WinnerPlayerId));
        }
        else if (survivingPlayers.Length == 0)
        {
            Status = CombatStatus.Draw;
            RecordEvent(new CombatEvent(CombatEventKind.BattleDrawn));
        }
    }

    private OrderOutcome Reject(CombatOrder order, OrderResult reason)
    {
        RecordEvent(new CombatEvent(CombatEventKind.OrderRejected, order.PlayerId, order.VesselId, RejectionReason: reason));
        return new OrderOutcome(order, reason);
    }

    private void RecordEvent(CombatEvent battleEvent)
    {
        events.Add(battleEvent);
        EventRecorded?.Invoke(battleEvent);
    }

    private static void ValidateConfig(CombatSettings config, Arena field)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.VesselSpeed, nameof(config.VesselSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MissileSpeed, nameof(config.MissileSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.AsteroidSpeed, nameof(config.AsteroidSpeed));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.RotationStepRadians, nameof(config.RotationStepRadians));

        if (config.MissileAmmoCost is int ammoCost)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ammoCost, nameof(config.MissileAmmoCost));

        if (config.RefuelEnabled)
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(config.MaxFuelTransfer, nameof(config.MaxFuelTransfer));

        if (config.AsteroidSpawnPeriod is int period)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(period, nameof(config.AsteroidSpawnPeriod));
            if (config.AsteroidSeeds.Count == 0)
                throw new ArgumentException("Asteroid spawns are required when periodic spawning is enabled.", nameof(config));

            foreach (var spawn in config.AsteroidSeeds)
            {
                if (!field.Contains(spawn.Position.X, spawn.Position.Y))
                    throw new ArgumentOutOfRangeException(nameof(config), "Asteroid spawn position is outside the battlefield.");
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
