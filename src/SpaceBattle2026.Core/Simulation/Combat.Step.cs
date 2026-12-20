namespace SpaceBattle2026.Core;

public sealed partial class Combat
{
    private void MoveRocks()
    {
        var lost = new HashSet<int>();
        foreach (var rock in rocks.AsEnumerable().Reverse())
        {
            var trail = WalkCells(rock.Position, rock.Velocity).ToArray();
            var moved = true;
            try
            {
                resolver.Resolve<ICommand>("StraightMove", rock.Item).Execute();
            }
            catch (OutsideBattlefieldException)
            {
                moved = false;
            }

            if (moved)
                EmitEvent(new CombatEvent(CombatEventKind.MeteoriteMoved, ObjectId: rock.Id, Position: rock.Position));

            foreach (var cell in trail)
            {
                if (arena.Contains(cell.X, cell.Y))
                    ApplyRockHit(rock.Id, cell);
            }

            if (!moved)
                lost.Add(rock.Id);
        }

        if (lost.Count > 0)
            rocks.RemoveAll(rock => lost.Contains(rock.Id));
    }

    private void SpawnRockIfDue()
    {
        if (settings.AsteroidSpawnPeriod is not int period || turnNumber % period != 0)
            return;

        var seed = settings.AsteroidSeeds[spawnCursor % settings.AsteroidSeeds.Count];
        spawnCursor++;
        var rock = new Asteroid(nextProjectileId++, seed.Position, seed.Direction, settings.AsteroidSpeed);
        rocks.Add(rock);
        EmitEvent(new CombatEvent(CombatEventKind.MeteoriteSpawned, ObjectId: rock.Id, Position: rock.Position));
        ApplyRockHit(rock.Id, rock.Position);
    }

    private void ApplyRockHit(int meteoriteId, IntVector cell)
    {
        var victims = new List<Vessel>();
        foreach (var ship in vesselsById.Values)
        {
            if (ship.IsActive && ship.Position == cell)
                victims.Add(ship);
        }

        if (victims.Count == 0)
            return;

        EmitEvent(new CombatEvent(CombatEventKind.CollisionDetected, ObjectId: meteoriteId, Position: cell));
        victims.ForEach(DeactivateVessel);
    }

    private void MoveProjectiles()
    {
        var lost = new HashSet<int>();
        foreach (var missile in projectiles.AsEnumerable().Reverse())
        {
            var trail = WalkCells(missile.Position, missile.Velocity).ToArray();
            var impact = trail
                .Select(cell => new
                {
                    Cell = cell,
                    Targets = vesselsById.Values
                        .Where(ship => ship.IsActive
                            && (ship.Position == cell
                                || (movedFrom.TryGetValue(ship.Id, out var previous) && previous == cell))
                            && (settings.AllowFriendlyFire || ship.PlayerId != missile.OwnerPlayerId))
                        .ToArray()
                })
                .FirstOrDefault(entry => entry.Targets.Length > 0);

            if (impact is not null)
            {
                lost.Add(missile.Id);
                EmitEvent(new CombatEvent(CombatEventKind.CollisionDetected, ObjectId: missile.Id, Position: impact.Cell));
                foreach (var target in impact.Targets)
                    DeactivateVessel(target);
                continue;
            }

            try
            {
                resolver.Resolve<ICommand>("StraightMove", missile.Item).Execute();
            }
            catch (OutsideBattlefieldException)
            {
                lost.Add(missile.Id);
            }
        }

        if (lost.Count > 0)
            projectiles.RemoveAll(missile => lost.Contains(missile.Id));
    }

    private static IEnumerable<IntVector> WalkCells(IntVector start, IntVector velocity)
    {
        var steps = Math.Max(Math.Abs(velocity.X), Math.Abs(velocity.Y));
        return Enumerable.Range(1, steps).Select(step =>
        {
            var ratio = step / (double)steps;
            return new IntVector(
                start.X + (int)Math.Round(velocity.X * ratio),
                start.Y + (int)Math.Round(velocity.Y * ratio));
        });
    }

    private void HandleHullCollisions()
    {
        var order = new List<IntVector>();
        var buckets = new Dictionary<IntVector, List<Vessel>>();
        foreach (var ship in vesselsById.Values)
        {
            if (!ship.IsActive)
                continue;

            if (!buckets.TryGetValue(ship.Position, out var bucket))
            {
                bucket = [];
                buckets.Add(ship.Position, bucket);
                order.Add(ship.Position);
            }

            bucket.Add(ship);
        }

        foreach (var cell in order)
        {
            if (buckets[cell].Count > 1)
                resolver.Resolve<ICommand>("Collisions.Vessel", (object)buckets[cell].ToArray()).Execute();
        }
    }
}
