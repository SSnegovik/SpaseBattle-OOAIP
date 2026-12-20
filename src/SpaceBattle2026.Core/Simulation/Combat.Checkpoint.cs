namespace SpaceBattle2026.Core;

internal sealed record CombatCheckpoint(
    CombatSettings Settings,
    CombatSnapshot State,
    VesselMotion[] Motion,
    int NextProjectileId,
    int SpawnCursor,
    CombatEvent[] Events);

internal sealed record VesselMotion(double Speed, double BaseDirection, int DirectionStep);

public sealed partial class Combat
{
    internal CombatCheckpoint CaptureCheckpoint()
    {
        if (settings.CollisionStrategies is not null)
            throw new InvalidOperationException("A combat with in-memory collision strategies cannot be saved.");

        return new CombatCheckpoint(
            settings,
            GetSnapshot(),
            vesselsById.Values.Select(vessel => new VesselMotion(
                (double)vessel.Item.GetValue("Speed"),
                (double)vessel.Item.GetValue("BaseDirection"),
                (int)vessel.Item.GetValue("DirectionStep"))).ToArray(),
            nextProjectileId,
            spawnCursor,
            eventLog.ToArray());
    }

    internal static Combat RestoreCheckpoint(CombatCheckpoint checkpoint)
    {
        var settings = checkpoint.Settings;
        var state = checkpoint.State;
        var combat = new Combat(settings with { InitialVessels = [] })
        {
            turnNumber = state.Step,
            Status = state.Status,
            WinnerPlayerId = state.WinnerPlayerId,
            nextProjectileId = checkpoint.NextProjectileId,
            spawnCursor = checkpoint.SpawnCursor
        };

        for (var index = 0; index < state.Vessels.Count; index++)
        {
            var saved = state.Vessels[index];
            var motion = checkpoint.Motion[index];
            var vessel = new Vessel(saved.VesselId, saved.PlayerId, saved.Position, saved.Direction,
                motion.Speed, saved.Fuel, saved.Missiles, saved.IsTanker) { IsActive = saved.IsActive };
            vessel.Item.SetValue("BaseDirection", motion.BaseDirection);
            vessel.Item.SetValue("DirectionStep", motion.DirectionStep);
            combat.vesselsById.Add(vessel.Id, vessel);
        }

        foreach (var missile in state.Missiles)
        {
            combat.projectiles.Add(new Missile(
                missile.Id, missile.OwnerPlayerId, missile.Position, missile.Direction, settings.MissileSpeed));
        }

        foreach (var meteorite in state.Meteorites)
            combat.rocks.Add(new Asteroid(meteorite.Id, meteorite.Position, meteorite.Direction, settings.AsteroidSpeed));

        combat.eventLog.Clear();
        combat.eventLog.AddRange(checkpoint.Events);
        return combat;
    }
}
