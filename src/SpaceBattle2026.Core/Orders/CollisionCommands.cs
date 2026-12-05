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
        var collidingIds = ordered.Select(ship => ship.Id).ToHashSet();
        var occupied = allActiveShips
            .Where(ship => !collidingIds.Contains(ship.Id))
            .Select(ship => ship.Position)
            .ToHashSet();

        var rotatableFactory = scope.Resolve<IRotatableObjectAdapterFactory>("IRotatableObject.AdapterFactory");
        var movingFactory = scope.Resolve<IMovingObjectAdapterFactory>("IMovingObject.AdapterFactory");
        var halfTurn = rotation.DirectionCount / 2;

        foreach (var ship in ordered)
        {
            var rotatable = rotatableFactory.Create(ship.Item);
            var nextStep = rotation.AdvanceStep(rotatable.DirectionStep, halfTurn);
            rotatable.DirectionStep = nextStep;
            rotatable.Direction = rotation.ComputeAngle(rotatable.BaseDirection, nextStep);
            recordEvent(new CombatEvent(CombatEventKind.ShipDirectionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
        }

        foreach (var ship in ordered)
        {
            var velocity = ship.Velocity;
            var preferredX = (long)ship.Position.X + velocity.X;
            var preferredY = (long)ship.Position.Y + velocity.Y;
            if (field.Contains(preferredX, preferredY))
            {
                var preferred = new IntVector((int)preferredX, (int)preferredY);
                if (!occupied.Contains(preferred))
                {
                    scope.Resolve<ICommand>("StraightMove", ship.Item).Execute();
                    occupied.Add(preferred);
                    recordEvent(new CombatEvent(CombatEventKind.ShipPositionChanged, ship.PlayerId, ship.Id, Position: ship.Position));
                    continue;
                }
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
        var best = origin;
        var bestDistance = int.MaxValue;
        for (var x = 0; x < field.Width; x++)
        {
            for (var y = 0; y < field.Height; y++)
            {
                var candidate = new IntVector(x, y);
                if (occupied.Contains(candidate))
                    continue;

                var distance = Math.Abs(x - origin.X) + Math.Abs(y - origin.Y);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = candidate;
                }
            }
        }

        return best;
    }
}
