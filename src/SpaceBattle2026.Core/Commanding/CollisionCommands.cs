namespace SpaceBattle2026.Core;

internal sealed class DestroyCollidingShipsCommand(
    IReadOnlyList<Vessel> collidingShips,
    Action<Vessel> disableShip,
    Action<CombatEvent> recordEvent) : ICommand
{
    public void Execute()
    {
        recordEvent(new CombatEvent(CombatEventKind.CollisionDetected, Position: collidingShips[0].Position));
        foreach (var ship in collidingShips)
            disableShip(ship);
    }
}

internal sealed class BounceCollidingShipsCommand(
    IReadOnlyList<Vessel> collidingShips,
    IReadOnlyList<Vessel> allActiveShips,
    Arena field,
    MatchScope scope,
    RotationSettings rotation,
    Action<CombatEvent> recordEvent) : ICommand
{
    public void Execute()
    {
        var collisionCell = collidingShips[0].Position;
        recordEvent(new CombatEvent(CombatEventKind.CollisionDetected, Position: collisionCell));

        var ordered = collidingShips.OrderBy(ship => ship.Id).ToArray();
        var collidingIds = new HashSet<int>();
        foreach (var ship in ordered)
            collidingIds.Add(ship.Id);

        var occupied = new HashSet<IntVector>();
        foreach (var ship in allActiveShips)
        {
            if (!collidingIds.Contains(ship.Id))
                occupied.Add(ship.Position);
        }

        var rotatableFactory = scope.Resolve<IRotatableObjectAdapterFactory>("IRotatableObject.AdapterFactory");
        var movingFactory = scope.Resolve<IMovingObjectAdapterFactory>("IMovingObject.AdapterFactory");
        var halfTurn = rotation.DirectionCount / 2;

        foreach (var ship in ordered)
        {
            var rotatable = rotatableFactory.Create(ship.Item);
            var turnedStep = rotation.AdvanceStep(rotatable.DirectionStep, halfTurn);
            rotatable.Direction = rotation.ComputeAngle(rotatable.BaseDirection, turnedStep);
            rotatable.DirectionStep = turnedStep;
            recordEvent(new CombatEvent(CombatEventKind.ShipDirectionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
        }

        foreach (var ship in ordered)
        {
            var velocity = ship.Velocity;
            var targetX = (long)ship.Position.X + velocity.X;
            var targetY = (long)ship.Position.Y + velocity.Y;
            var preferred = field.Contains(targetX, targetY)
                ? new IntVector((int)targetX, (int)targetY)
                : (IntVector?)null;

            if (preferred is IntVector cell && !occupied.Contains(cell))
            {
                scope.Resolve<ICommand>("StraightMove", ship.Item).Execute();
                occupied.Add(cell);
                recordEvent(new CombatEvent(CombatEventKind.ShipPositionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
                continue;
            }

            var fallback = FindFreeCell(field, collisionCell, occupied);
            occupied.Add(fallback);
            if (fallback != ship.Position)
            {
                movingFactory.Create(ship.Item).Position = fallback;
                recordEvent(new CombatEvent(CombatEventKind.ShipPositionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
            }
        }
    }

    private static IntVector FindFreeCell(Arena field, IntVector origin, HashSet<IntVector> occupied)
    {
        var candidates = new List<IntVector>();
        for (var x = 0; x < field.Width; x++)
        {
            for (var y = 0; y < field.Height; y++)
            {
                var cell = new IntVector(x, y);
                if (!occupied.Contains(cell))
                    candidates.Add(cell);
            }
        }

        return candidates
            .OrderBy(cell => Math.Abs(cell.X - origin.X) + Math.Abs(cell.Y - origin.Y))
            .ThenBy(cell => cell.X)
            .ThenBy(cell => cell.Y)
            .FirstOrDefault(origin);
    }
}
