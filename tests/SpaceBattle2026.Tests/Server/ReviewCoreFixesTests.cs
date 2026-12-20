using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class ReviewCoreFixesTests
{
    [Fact]
    public void AppliesMeteoriteHitsInsideFieldBeforeRockLeaves()
    {
        var combat = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 1,
            VesselSpeed = 1,
            AsteroidSpeed = 3,
            AsteroidSpawnPeriod = 1,
            AsteroidSeeds = [new AsteroidSeed(new IntVector(2, 0), 0d)],
            InitialVessels = [new VesselSeed(10, 1, new(4, 0), 0d, 0)]
        });

        combat.AdvanceStep();
        Assert.Single(combat.GetSnapshot().Meteorites);

        combat.AdvanceStep();
        var snapshot = combat.GetSnapshot();
        Assert.False(snapshot.Vessels.Single(v => v.VesselId == 10).IsActive);
        var remainingRock = Assert.Single(snapshot.Meteorites);
        Assert.Equal(new IntVector(2, 0), remainingRock.Position);
    }

    [Fact]
    public void ReturnsReadOnlyCollectionsInSnapshot()
    {
        var combat = new Combat(new CombatSettings
        {
            Width = 3,
            Height = 3,
            VesselSpeed = 1,
            InitialVessels = [new VesselSeed(10, 1, new(1, 1), 0d, 1)]
        });

        var snapshot = combat.GetSnapshot();
        var vessels = Assert.IsAssignableFrom<IList<VesselSnapshot>>(snapshot.Vessels);
        Assert.True(vessels.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => vessels.Add(snapshot.Vessels[0]));

        var events = Assert.IsAssignableFrom<IList<CombatEvent>>(combat.Events);
        Assert.True(events.IsReadOnly);
    }
}
