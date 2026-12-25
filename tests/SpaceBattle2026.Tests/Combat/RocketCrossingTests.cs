using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class RocketCrossingTests
{
    [Fact]
    public void RocketHitsShipThatMovesThroughItsPathOnTheWay()
    {
        var battle = new Combat(new CombatSettings
        {
            Width = 10,
            Height = 5,
            VesselSpeed = 1,
            MissileSpeed = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(20, 2, new(5, 2), Math.PI, Fuel: 5, Missiles: 0)
            ]
        });

        battle.Submit(CombatOrder.Fire(1, 10));
        battle.Submit(CombatOrder.Move(2, 20));
        Assert.True(battle.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(battle.ProcessNextCommand()!.Value.Succeeded);
        battle.AdvanceStep();
        Assert.True(battle.GetSnapshot().Vessels.Single(ship => ship.VesselId == 20).IsActive);

        battle.Submit(CombatOrder.Move(2, 20));
        Assert.True(battle.ProcessNextCommand()!.Value.Succeeded);
        battle.AdvanceStep();

        var snapshot = battle.GetSnapshot();
        Assert.False(snapshot.Vessels.Single(ship => ship.VesselId == 20).IsActive);
        Assert.Equal(CombatStatus.Won, snapshot.Status);
        Assert.Equal(1, snapshot.WinnerPlayerId);
    }
}
