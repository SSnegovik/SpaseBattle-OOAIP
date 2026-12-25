namespace SpaceBattle2026.Core;

public sealed partial class Combat
{
    private readonly CombatSettings settings;
    private readonly Arena arena;
    private readonly MatchScope resolver;
    private readonly RotationSettings rotationPlan;
    private readonly Dictionary<int, Vessel> vesselsById = new();
    private readonly List<Missile> projectiles = [];
    private readonly Dictionary<int, IntVector> movedFrom = new();
    private readonly List<Asteroid> rocks = [];
    private readonly Queue<CombatOrder> orderQueue = new();
    private readonly List<CombatEvent> eventLog = [];
    private int turnNumber;
    private int nextProjectileId = 1;
    private int spawnCursor;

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

    public Combat(CombatSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        this.settings = settings;
        arena = new Arena(settings.Width, settings.Height);
        EnsureSettingsValid(settings, arena);
        rotationPlan = RotationSettings.FromStep(settings.RotationStepRadians);
        resolver = new MatchScope(settings, arena);

        ConfigureOrderPipeline();
        ConfigureCollisionPipeline(settings);
        resolver.ConfigureCollisionRule(settings);

        foreach (var spawn in settings.InitialVessels)
            CreateSeededVessel(spawn);

        EmitEvent(new CombatEvent(CombatEventKind.BattleObjectsCreated));
        EmitEvent(new CombatEvent(CombatEventKind.BattleStarted));
    }

    public CombatStatus Status { get; private set; } = CombatStatus.InProgress;
    public int? WinnerPlayerId { get; private set; }
    public int Step => turnNumber;
    public IReadOnlyList<CombatEvent> Events => eventLog.AsReadOnly();
    public event Action<CombatEvent>? EventRecorded;

    public Vessel AddShip(int shipId, int playerId, IntVector position, IntVector velocity, int fuel)
    {
        if (!arena.Contains(position.X, position.Y))
            throw new ArgumentOutOfRangeException(nameof(position));

        var ship = new Vessel(shipId, playerId, position, Math.Atan2(velocity.Y, velocity.X), double.Hypot(velocity.X, velocity.Y), fuel);
        vesselsById.Add(shipId, ship);
        return ship;
    }

    public CombatSnapshot GetSnapshot()
    {
        var vesselViews = Array.AsReadOnly(vesselsById.Values.Select(ship => ship.ToSnapshot()).ToArray());
        var missileViews = Array.AsReadOnly(projectiles.Select(missile => missile.ToSnapshot()).ToArray());
        var rockViews = Array.AsReadOnly(rocks.Select(meteorite => meteorite.ToSnapshot()).ToArray());

        return new CombatSnapshot(
            settings.Width,
            settings.Height,
            turnNumber,
            Status,
            WinnerPlayerId,
            vesselViews,
            missileViews,
            rockViews);
    }

    public void Submit(MovementOrder order) => Submit(CombatOrder.Move(order.PlayerId, order.VesselId));

    public void Submit(CombatOrder order)
    {
        orderQueue.Enqueue(order);
        EmitEvent(new CombatEvent(CombatEventKind.OrderReceived, order.PlayerId, order.VesselId));
    }

    public (MovementOrder Order, OrderResult Result)? ProcessNextOrder() =>
        ProcessNextCommand() is { } outcome
            ? (new MovementOrder(outcome.Order.PlayerId, outcome.Order.VesselId), outcome.Result)
            : null;

    public OrderOutcome? ProcessNextCommand()
    {
        if (!orderQueue.TryDequeue(out var order))
            return null;

        if (Status != CombatStatus.InProgress)
            return DeclineOrder(order, OrderResult.BattleFinished);

        if (!vesselsById.TryGetValue(order.VesselId, out var ship))
            return DeclineOrder(order, OrderResult.ShipNotFound);

        if (ship.PlayerId != order.PlayerId)
            return DeclineOrder(order, OrderResult.ShipNotOwnedByPlayer);

        if (!ship.IsActive)
            return DeclineOrder(order, OrderResult.ShipDisabled);

        try
        {
            resolver.Resolve<ICommand>($"Orders.{order.Kind}", ship, order).Execute();
            return new OrderOutcome(order, OrderResult.Executed);
        }
        catch (OrderRejectedException error)
        {
            return DeclineOrder(order, error.Reason);
        }
    }

    public StepResult AdvanceStep()
    {
        if (Status != CombatStatus.InProgress)
            return new StepResult(turnNumber, Status, WinnerPlayerId);

        turnNumber++;
        MoveRocks();
        SpawnRockIfDue();
        MoveProjectiles();
        movedFrom.Clear();
        HandleHullCollisions();
        EvaluateOutcome();
        return new StepResult(turnNumber, Status, WinnerPlayerId);
    }

}
