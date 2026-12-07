using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class BattleMechanicsTests
{
    [Fact]
    public void InitializesTwoFleetsFromConfigAndExposesBattleSnapshot()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 8,
            Height = 6,
            VesselSpeed = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 5, Missiles: 3),
                new VesselSeed(11, 1, new(0, 1), 0d, Fuel: 10, Missiles: 0, IsTanker: true),
                new VesselSeed(20, 2, new(6, 4), Math.PI, Fuel: 4, Missiles: 2),
                new VesselSeed(21, 2, new(7, 4), Math.PI, Fuel: 9, Missiles: 0, IsTanker: true, Speed: 1)
            ]
        });

        var snapshot = match.GetSnapshot();
        Assert.Equal(8, snapshot.Width);
        Assert.Equal(6, snapshot.Height);
        Assert.Equal(0, snapshot.Step);
        Assert.Equal(0, match.Step);
        Assert.Equal(CombatStatus.InProgress, snapshot.Status);
        Assert.Equal(CombatStatus.InProgress, match.Status);
        Assert.Null(snapshot.WinnerPlayerId);
        Assert.Null(match.WinnerPlayerId);
        Assert.Equal(4, snapshot.Vessels.Count);
        Assert.Empty(snapshot.Missiles);
        Assert.Empty(snapshot.Meteorites);

        var p1Fighter = Assert.Single(snapshot.Vessels, ship => ship.VesselId == 10);
        Assert.Equal((1, new IntVector(1, 1), 0d, new IntVector(2, 0), 5, 3, false, true),
            (p1Fighter.PlayerId, p1Fighter.Position, p1Fighter.Direction, p1Fighter.Velocity, p1Fighter.Fuel, p1Fighter.Missiles, p1Fighter.IsTanker, p1Fighter.IsActive));

        var p2Tanker = Assert.Single(snapshot.Vessels, ship => ship.VesselId == 21);
        Assert.Equal((2, new IntVector(7, 4), Math.PI, new IntVector(-1, 0), 9, 0, true, true),
            (p2Tanker.PlayerId, p2Tanker.Position, p2Tanker.Direction, p2Tanker.Velocity, p2Tanker.Fuel, p2Tanker.Missiles, p2Tanker.IsTanker, p2Tanker.IsActive));

        Assert.Equal(
            [CombatEventKind.BattleObjectsCreated, CombatEventKind.BattleStarted],
            match.Events.Select(e => e.Kind).ToArray());
    }

    [Fact]
    public void RotatesClockwiseAndCounterClockwiseAndMovesWithFuelRule()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            VesselSpeed = 2,
            RotationStepRadians = Math.PI / 2,
            MovementFuelCost = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(2, 2), 0d, Fuel: 3),
                new VesselSeed(20, 2, new(5, 5), Math.PI, Fuel: 3)
            ]
        });

        match.Submit(CombatOrder.RotateCounterClockwise(1, 10));
        match.Submit(CombatOrder.Move(1, 10));
        match.Submit(CombatOrder.RotateClockwise(1, 10));
        match.Submit(CombatOrder.RotateClockwise(1, 10));
        match.Submit(CombatOrder.Move(1, 10));

        var ccw = match.ProcessNextCommand()!.Value;
        Assert.True(ccw.Succeeded);
        Assert.Equal(Math.PI / 2, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction, 6);

        var moveUp = match.ProcessNextCommand()!.Value;
        Assert.True(moveUp.Succeeded);
        var shipAfterUp = match.GetSnapshot().Vessels.Single(s => s.VesselId == 10);
        Assert.Equal((new IntVector(2, 4), 1), (shipAfterUp.Position, shipAfterUp.Fuel));

        Assert.True(match.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(match.ProcessNextCommand()!.Value.Succeeded);
        Assert.Equal(-Math.PI / 2, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction, 6);

        var rejectedMove = match.ProcessNextCommand()!.Value;
        Assert.False(rejectedMove.Succeeded);
        Assert.Equal(OrderResult.InsufficientFuel, rejectedMove.Result);
        Assert.Equal(new IntVector(2, 4), match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Position);
    }

    [Fact]
    public void FiresRocketsWithAmmoLimitAndRejectsWhenOutOfAmmo()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 2,
            MissileAmmoCost = 1,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(20, 2, new(5, 5), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        match.Submit(CombatOrder.Fire(1, 10));
        match.Submit(CombatOrder.Fire(1, 10));

        var first = match.ProcessNextCommand()!.Value;
        Assert.True(first.Succeeded);
        var afterFirst = match.GetSnapshot();
        Assert.Equal(0, afterFirst.Vessels.Single(s => s.VesselId == 10).Missiles);
        var missile = Assert.Single(afterFirst.Missiles);
        Assert.True(missile.Id > 0);
        Assert.Equal((1, new IntVector(1, 2), 0d, new IntVector(2, 0)),
            (missile.OwnerPlayerId, missile.Position, missile.Direction, missile.Velocity));
        var firedEvent = Assert.Single(match.Events, e => e.Kind == CombatEventKind.RocketFired);
        Assert.Equal((1, 10, missile.Id, new IntVector(1, 2)),
            (firedEvent.PlayerId, firedEvent.VesselId, firedEvent.ObjectId, firedEvent.Position));

        var second = match.ProcessNextCommand()!.Value;
        Assert.False(second.Succeeded);
        Assert.Equal(OrderResult.InsufficientRockets, second.Result);
        var rejectedEvent = match.Events.Last(e => e.Kind == CombatEventKind.OrderRejected);
        Assert.Equal((1, 10, OrderResult.InsufficientRockets),
            (rejectedEvent.PlayerId, rejectedEvent.VesselId, rejectedEvent.RejectionReason));
        Assert.Single(match.GetSnapshot().Missiles);
        Assert.Equal(0, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Missiles);

        var step1 = match.AdvanceStep();
        Assert.Equal(CombatStatus.InProgress, step1.Status);
        Assert.Equal(new IntVector(3, 2), Assert.Single(match.GetSnapshot().Missiles).Position);
    }

    [Fact]
    public void FiresRocketsWhenAmmoLimitIsDisabled()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 1,
            MissileAmmoCost = null,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 0, Missiles: 0),
                new VesselSeed(20, 2, new(5, 5), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        match.Submit(CombatOrder.Fire(1, 10));
        var outcome = match.ProcessNextCommand()!.Value;

        Assert.True(outcome.Succeeded);
        Assert.Single(match.GetSnapshot().Missiles);
        Assert.Equal(0, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Missiles);
    }

    [Fact]
    public void TransfersFuelFromOwnAvailableTankerAndPreservesBalancesOnRejection()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            RefuelEnabled = true,
            MaxFuelTransfer = 4,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 1),
                new VesselSeed(11, 1, new(1, 2), 0d, Fuel: 5, IsTanker: true),
                new VesselSeed(12, 1, new(1, 3), 0d, Fuel: 5, IsTanker: false),
                new VesselSeed(20, 2, new(4, 1), Math.PI, Fuel: 8, IsTanker: true)
            ]
        });

        match.Submit(CombatOrder.Refuel(1, 10, 11, 3));
        var first = match.ProcessNextCommand()!.Value;
        Assert.True(first.Succeeded);
        Assert.Equal(4, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel);
        Assert.Equal(2, match.GetSnapshot().Vessels.Single(s => s.VesselId == 11).Fuel);

        match.Submit(CombatOrder.Refuel(1, 10, 11, 5));
        var partial = match.ProcessNextCommand()!.Value;
        Assert.True(partial.Succeeded);
        Assert.Equal(6, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel);
        Assert.Equal(0, match.GetSnapshot().Vessels.Single(s => s.VesselId == 11).Fuel);
        var transferEvent = match.Events.Last(e => e.Kind == CombatEventKind.FuelTransferred);
        Assert.Equal((1, 10, 11, 2), (transferEvent.PlayerId, transferEvent.VesselId, transferEvent.SecondaryShipId, transferEvent.Amount));

        match.Submit(CombatOrder.Refuel(1, 10, 11, 1));
        var emptyTanker = match.ProcessNextCommand()!.Value;
        Assert.False(emptyTanker.Succeeded);
        Assert.Equal(OrderResult.InsufficientFuel, emptyTanker.Result);
        Assert.Equal(6, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel);
        Assert.Equal(0, match.GetSnapshot().Vessels.Single(s => s.VesselId == 11).Fuel);

        match.Submit(CombatOrder.Refuel(1, 10, 11, 0));
        var nonPositive = match.ProcessNextCommand()!.Value;
        Assert.Equal(OrderResult.InvalidRefuelAmount, nonPositive.Result);

        match.Submit(CombatOrder.Refuel(1, 10, 10, 1));
        Assert.Equal(OrderResult.TankerUnavailable, match.ProcessNextCommand()!.Value.Result);

        match.Submit(CombatOrder.Refuel(1, 10, 99, 1));
        Assert.Equal(OrderResult.TankerUnavailable, match.ProcessNextCommand()!.Value.Result);

        match.Submit(CombatOrder.Refuel(1, 10, 20, 1));
        Assert.Equal(OrderResult.TankerUnavailable, match.ProcessNextCommand()!.Value.Result);

        match.Submit(CombatOrder.Refuel(1, 10, 12, 1));
        Assert.Equal(OrderResult.TankerUnavailable, match.ProcessNextCommand()!.Value.Result);
        Assert.Equal(5, match.GetSnapshot().Vessels.Single(s => s.VesselId == 12).Fuel);
        Assert.Equal(8, match.GetSnapshot().Vessels.Single(s => s.VesselId == 20).Fuel);
    }

    [Fact]
    public void RejectsRefuelWhenDisabledOrTankerIsDisabled()
    {
        var disabledRuleBattle = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            RefuelEnabled = false,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 1),
                new VesselSeed(11, 1, new(1, 2), 0d, Fuel: 5, IsTanker: true),
                new VesselSeed(20, 2, new(4, 4), Math.PI, Fuel: 3)
            ]
        });

        disabledRuleBattle.Submit(CombatOrder.Refuel(1, 10, 11, 2));
        var disabledOutcome = disabledRuleBattle.ProcessNextCommand()!.Value;
        Assert.False(disabledOutcome.Succeeded);
        Assert.Equal(OrderResult.RefuelDisabled, disabledOutcome.Result);
        Assert.Equal(1, disabledRuleBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel);
        Assert.Equal(5, disabledRuleBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 11).Fuel);

        var destroyedTankerBattle = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            RefuelEnabled = true,
            MaxFuelTransfer = 3,
            MissileSpeed = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 0), 0d, Fuel: 1),
                new VesselSeed(11, 1, new(2, 2), 0d, Fuel: 5, IsTanker: true),
                new VesselSeed(20, 2, new(4, 2), Math.PI, Fuel: 3, Missiles: 1)
            ]
        });

        destroyedTankerBattle.Submit(CombatOrder.Fire(2, 20));
        Assert.True(destroyedTankerBattle.ProcessNextCommand()!.Value.Succeeded);
        destroyedTankerBattle.AdvanceStep();
        Assert.False(destroyedTankerBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 11).IsActive);

        destroyedTankerBattle.Submit(CombatOrder.Refuel(1, 10, 11, 2));
        Assert.Equal(OrderResult.TankerUnavailable, destroyedTankerBattle.ProcessNextCommand()!.Value.Result);
        Assert.Equal(1, destroyedTankerBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel);
        Assert.Equal(5, destroyedTankerBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 11).Fuel);

        destroyedTankerBattle.Submit(CombatOrder.Move(1, 11));
        Assert.Equal(OrderResult.ShipDisabled, destroyedTankerBattle.ProcessNextCommand()!.Value.Result);
    }

    [Fact]
    public void SpawnsMeteoritesPeriodicallyMovesThemSlowerThanShipsAndDeterminesWinner()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            VesselSpeed = 2,
            AsteroidSpeed = 1,
            AsteroidSpawnPeriod = 2,
            AsteroidSeeds =
            [
                new AsteroidSeed(new(0, 2), 0d),
                new AsteroidSeed(new(5, 0), 0d)
            ],
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 4), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(2, 2), Math.PI, Fuel: 0)
            ]
        });

        match.Submit(CombatOrder.Move(1, 10));
        Assert.True(match.ProcessNextCommand()!.Value.Succeeded);
        Assert.Equal(new IntVector(2, 4), match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Position);

        var step1 = match.AdvanceStep();
        Assert.Equal((1, CombatStatus.InProgress, (int?)null), (step1.Step, step1.Status, step1.WinnerPlayerId));
        Assert.Empty(match.GetSnapshot().Meteorites);

        var step2 = match.AdvanceStep();
        Assert.Equal(CombatStatus.InProgress, step2.Status);
        var spawned = Assert.Single(match.GetSnapshot().Meteorites);
        Assert.True(spawned.Id > 0);
        Assert.Equal((new IntVector(0, 2), 0d, new IntVector(1, 0)), (spawned.Position, spawned.Direction, spawned.Velocity));

        var step3 = match.AdvanceStep();
        Assert.Equal(CombatStatus.InProgress, step3.Status);
        Assert.Equal(new IntVector(1, 2), Assert.Single(match.GetSnapshot().Meteorites).Position);

        var step4 = match.AdvanceStep();
        Assert.Equal((4, CombatStatus.Won, (int?)1), (step4.Step, step4.Status, step4.WinnerPlayerId));
        Assert.False(match.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);
        Assert.Equal(2, match.GetSnapshot().Meteorites.Count);

        var afterEndStep = match.AdvanceStep();
        Assert.Equal((4, CombatStatus.Won, (int?)1), (afterEndStep.Step, afterEndStep.Status, afterEndStep.WinnerPlayerId));

        match.Submit(CombatOrder.Move(1, 10));
        Assert.Equal(OrderResult.BattleFinished, match.ProcessNextCommand()!.Value.Result);
    }

    [Fact]
    public void RemovesOffFieldMeteoritesAndRocketsAndSkipsMeteoriteSpawnWhenDisabled()
    {
        var singleFleetBattle = new Combat(new CombatSettings
        {
            Width = 3,
            Height = 3,
            MissileSpeed = 2,
            AsteroidSpeed = 1,
            AsteroidSpawnPeriod = 1,
            AsteroidSeeds = [new AsteroidSeed(new(2, 0), 0d)],
            InitialVessels = [new VesselSeed(10, 1, new(2, 2), 0d, Fuel: 0, Missiles: 1)]
        });

        singleFleetBattle.Submit(CombatOrder.Fire(1, 10));
        Assert.True(singleFleetBattle.ProcessNextCommand()!.Value.Succeeded);

        singleFleetBattle.AdvanceStep();
        Assert.Empty(singleFleetBattle.GetSnapshot().Missiles);
        Assert.Single(singleFleetBattle.GetSnapshot().Meteorites);
        Assert.Equal(CombatStatus.InProgress, singleFleetBattle.Status);

        singleFleetBattle.AdvanceStep();
        Assert.Single(singleFleetBattle.GetSnapshot().Meteorites);

        var noMeteoriteBattle = new Combat(new CombatSettings
        {
            Width = 4,
            Height = 4,
            AsteroidSpawnPeriod = null,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 0), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(3, 3), Math.PI, Fuel: 0)
            ]
        });

        noMeteoriteBattle.AdvanceStep();
        noMeteoriteBattle.AdvanceStep();
        Assert.Empty(noMeteoriteBattle.GetSnapshot().Meteorites);
        Assert.Equal(CombatStatus.InProgress, noMeteoriteBattle.Status);
    }

    [Fact]
    public void SwitchesShipCollisionBetweenDestroyAndBounceUsingOnlyConfiguration()
    {
        static CombatSettings CreateConfig(HullCollisionMode behavior) => new()
        {
            Width = 5,
            Height = 5,
            VesselSpeed = 1,
            HullCollisionMode = behavior,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(3, 2), Math.PI, Fuel: 0)
            ]
        };

        var destroyBattle = new Combat(CreateConfig(HullCollisionMode.Destroy));
        destroyBattle.Submit(CombatOrder.Move(1, 10));
        destroyBattle.Submit(CombatOrder.Move(2, 20));
        Assert.True(destroyBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(destroyBattle.ProcessNextCommand()!.Value.Succeeded);

        var destroyStep = destroyBattle.AdvanceStep();
        Assert.Equal((1, CombatStatus.Draw, (int?)null), (destroyStep.Step, destroyStep.Status, destroyStep.WinnerPlayerId));
        Assert.All(destroyBattle.GetSnapshot().Vessels, ship => Assert.False(ship.IsActive));
        Assert.Contains(destroyBattle.Events, e => e.Kind == CombatEventKind.BattleDrawn);

        var bounceBattle = new Combat(CreateConfig(HullCollisionMode.Bounce));
        bounceBattle.Submit(CombatOrder.Move(1, 10));
        bounceBattle.Submit(CombatOrder.Move(2, 20));
        Assert.True(bounceBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(bounceBattle.ProcessNextCommand()!.Value.Succeeded);

        var bounceStep = bounceBattle.AdvanceStep();
        Assert.Equal((1, CombatStatus.InProgress, (int?)null), (bounceStep.Step, bounceStep.Status, bounceStep.WinnerPlayerId));
        var bouncedFirst = bounceBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10);
        var bouncedSecond = bounceBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20);
        Assert.True(bouncedFirst.IsActive);
        Assert.True(bouncedSecond.IsActive);
        Assert.Equal((new IntVector(1, 2), new IntVector(-1, 0)), (bouncedFirst.Position, bouncedFirst.Velocity));
        Assert.Equal((new IntVector(3, 2), new IntVector(1, 0)), (bouncedSecond.Position, bouncedSecond.Velocity));

        var edgeBounceBattle = new Combat(new CombatSettings
        {
            Width = 4,
            Height = 4,
            VesselSpeed = 1,
            HullCollisionMode = HullCollisionMode.Bounce,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(1, 2), Math.PI, Fuel: 0)
            ]
        });

        edgeBounceBattle.Submit(CombatOrder.Move(2, 20));
        Assert.True(edgeBounceBattle.ProcessNextCommand()!.Value.Succeeded);
        edgeBounceBattle.AdvanceStep();

        var edgeShip = edgeBounceBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10);
        var pushedShip = edgeBounceBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20);
        Assert.True(edgeShip.IsActive);
        Assert.True(pushedShip.IsActive);
        Assert.Equal((new IntVector(0, 2), new IntVector(-1, 0)), (edgeShip.Position, edgeShip.Velocity));
        Assert.Equal((new IntVector(1, 2), new IntVector(1, 0)), (pushedShip.Position, pushedShip.Velocity));
    }

    [Fact]
    public void SimultaneousRocketHitsEndTheBattleInADraw()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(20, 2, new(3, 2), Math.PI, Fuel: 0, Missiles: 1)
            ]
        });

        match.Submit(CombatOrder.Fire(1, 10));
        match.Submit(CombatOrder.Fire(2, 20));
        Assert.True(match.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(match.ProcessNextCommand()!.Value.Succeeded);

        var stepResult = match.AdvanceStep();
        Assert.Equal((1, CombatStatus.Draw, (int?)null), (stepResult.Step, stepResult.Status, stepResult.WinnerPlayerId));
        Assert.Empty(match.GetSnapshot().Missiles);
        Assert.All(match.GetSnapshot().Vessels, ship => Assert.False(ship.IsActive));
    }

    [Fact]
    public void EmitsStateChangeEventsOnlyAfterUpdatingBattleState()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            VesselSpeed = 1,
            MissileSpeed = 2,
            MovementFuelCost = 1,
            MissileAmmoCost = 1,
            RefuelEnabled = true,
            MaxFuelTransfer = 3,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 2, Missiles: 2),
                new VesselSeed(11, 1, new(0, 1), 0d, Fuel: 5, IsTanker: true),
                new VesselSeed(20, 2, new(5, 5), Math.PI, Fuel: 2)
            ]
        });

        var observed = new List<CombatEventKind>();
        match.EventRecorded += battleEvent =>
        {
            var snapshot = match.GetSnapshot();
            if (battleEvent.Kind == CombatEventKind.ShipPositionChanged)
            {
                observed.Add(battleEvent.Kind);
                Assert.Equal(new IntVector(2, 1), snapshot.Vessels.Single(s => s.VesselId == 10).Position);
                Assert.Equal(1, snapshot.Vessels.Single(s => s.VesselId == 10).Fuel);
            }
            else if (battleEvent.Kind == CombatEventKind.ShipDirectionChanged)
            {
                observed.Add(battleEvent.Kind);
                Assert.Equal(Math.PI / 2, snapshot.Vessels.Single(s => s.VesselId == 10).Direction, 6);
            }
            else if (battleEvent.Kind == CombatEventKind.RocketFired)
            {
                observed.Add(battleEvent.Kind);
                Assert.Single(snapshot.Missiles);
                Assert.Equal(1, snapshot.Vessels.Single(s => s.VesselId == 10).Missiles);
            }
            else if (battleEvent.Kind == CombatEventKind.FuelTransferred)
            {
                observed.Add(battleEvent.Kind);
                Assert.Equal(4, snapshot.Vessels.Single(s => s.VesselId == 10).Fuel);
                Assert.Equal(2, snapshot.Vessels.Single(s => s.VesselId == 11).Fuel);
            }
        };

        match.Submit(CombatOrder.Move(1, 10));
        match.Submit(CombatOrder.RotateCounterClockwise(1, 10));
        match.Submit(CombatOrder.Fire(1, 10));
        match.Submit(CombatOrder.Refuel(1, 10, 11, 3));

        while (match.ProcessNextCommand() is { } outcome)
            Assert.True(outcome.Succeeded);

        Assert.Equal(
            [
                CombatEventKind.ShipPositionChanged,
                CombatEventKind.ShipDirectionChanged,
                CombatEventKind.RocketFired,
                CombatEventKind.FuelTransferred
            ],
            observed);
    }

    [Fact]
    public void RejectsInvalidBattleConfiguration()
    {
        Assert.Throws<ArgumentNullException>(() => new Combat(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { VesselSpeed = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { MissileSpeed = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { AsteroidSpeed = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { RotationStepRadians = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { MissileAmmoCost = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { RefuelEnabled = true, MaxFuelTransfer = 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings { AsteroidSpawnPeriod = 0 }));
        Assert.Throws<ArgumentException>(() => new Combat(new CombatSettings { AsteroidSpawnPeriod = 2 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings
        {
            Width = 3,
            Height = 3,
            AsteroidSpawnPeriod = 1,
            AsteroidSeeds = [new AsteroidSeed(new(3, 0), 0d)]
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings
        {
            Width = 3,
            Height = 3,
            InitialVessels = [new VesselSeed(1, 1, new(3, 0), 0d, Fuel: 0)]
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings
        {
            InitialVessels = [new VesselSeed(1, 1, new(0, 0), 0d, Fuel: 0, Speed: -1)]
        }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Combat(new CombatSettings
        {
            InitialVessels = [new VesselSeed(1, 1, new(0, 0), 0d, Fuel: 0, Missiles: -1)]
        }));
    }

    [Fact]
    public void DetectsIntermediateRocketAndMeteoriteHitsAndRespectsAllowFriendlyFire()
    {
        var noFriendlyFireBattle = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 2,
            AllowFriendlyFire = false,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(11, 1, new(2, 2), 0d, Fuel: 0, Missiles: 0),
                new VesselSeed(20, 2, new(3, 2), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        noFriendlyFireBattle.Submit(CombatOrder.Fire(1, 10));
        Assert.True(noFriendlyFireBattle.ProcessNextCommand()!.Value.Succeeded);
        var stepNoFf = noFriendlyFireBattle.AdvanceStep();
        Assert.Equal((CombatStatus.Won, (int?)1), (stepNoFf.Status, stepNoFf.WinnerPlayerId));
        Assert.True(noFriendlyFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 11).IsActive);
        Assert.False(noFriendlyFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);

        var friendlyFireBattle = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 2,
            AllowFriendlyFire = true,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(11, 1, new(2, 2), 0d, Fuel: 0, Missiles: 0),
                new VesselSeed(20, 2, new(3, 2), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        friendlyFireBattle.Submit(CombatOrder.Fire(1, 10));
        Assert.True(friendlyFireBattle.ProcessNextCommand()!.Value.Succeeded);
        var stepFf = friendlyFireBattle.AdvanceStep();
        Assert.Equal(CombatStatus.InProgress, stepFf.Status);
        Assert.Empty(friendlyFireBattle.GetSnapshot().Missiles);
        Assert.False(friendlyFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 11).IsActive);
        Assert.True(friendlyFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);

        var intermediateHitBattle = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            MissileSpeed = 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(20, 2, new(2, 2), Math.PI, Fuel: 0, Missiles: 0),
                new VesselSeed(21, 2, new(3, 2), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        intermediateHitBattle.Submit(CombatOrder.Fire(1, 10));
        Assert.True(intermediateHitBattle.ProcessNextCommand()!.Value.Succeeded);
        intermediateHitBattle.AdvanceStep();
        Assert.Empty(intermediateHitBattle.GetSnapshot().Missiles);
        Assert.False(intermediateHitBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);
        Assert.True(intermediateHitBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 21).IsActive);

        var fastMeteoriteBattle = new Combat(new CombatSettings
        {
            Width = 6,
            Height = 6,
            AsteroidSpeed = 2,
            AsteroidSpawnPeriod = 1,
            AsteroidSeeds = [new AsteroidSeed(new(0, 2), 0d)],
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 5), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(1, 2), Math.PI, Fuel: 0)
            ]
        });

        fastMeteoriteBattle.AdvanceStep();
        Assert.True(fastMeteoriteBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);
        var hitStep = fastMeteoriteBattle.AdvanceStep();
        Assert.Equal((CombatStatus.Won, (int?)1), (hitStep.Status, hitStep.WinnerPlayerId));
        Assert.False(fastMeteoriteBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 20).IsActive);
    }

    [Fact]
    public void SeparatesShipsOnSameDirectionAndEdgeBounceCollisions()
    {
        var sameDirectionBattle = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            VesselSpeed = 1,
            HullCollisionMode = HullCollisionMode.Bounce,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(2, 2), 0d, Fuel: 0)
            ]
        });

        sameDirectionBattle.Submit(CombatOrder.Move(1, 10));
        Assert.True(sameDirectionBattle.ProcessNextCommand()!.Value.Succeeded);
        sameDirectionBattle.AdvanceStep();

        var afterSameDir = sameDirectionBattle.GetSnapshot().Vessels;
        Assert.All(afterSameDir, ship => Assert.True(ship.IsActive));
        Assert.NotEqual(afterSameDir[0].Position, afterSameDir[1].Position);

        var sameDirectionEdgeBattle = new Combat(new CombatSettings
        {
            Width = 4,
            Height = 4,
            VesselSpeed = 1,
            HullCollisionMode = HullCollisionMode.Bounce,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(0, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(0, 1), Math.PI / 2, Fuel: 0),
                new VesselSeed(30, 1, new(0, 3), 0d, Fuel: 0)
            ]
        });

        sameDirectionEdgeBattle.Submit(CombatOrder.Move(2, 20));
        sameDirectionEdgeBattle.Submit(CombatOrder.RotateClockwise(2, 20));
        Assert.True(sameDirectionEdgeBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(sameDirectionEdgeBattle.ProcessNextCommand()!.Value.Succeeded);
        sameDirectionEdgeBattle.AdvanceStep();

        var afterEdge = sameDirectionEdgeBattle.GetSnapshot().Vessels;
        Assert.All(afterEdge, ship => Assert.True(ship.IsActive));
        Assert.Equal(3, afterEdge.Select(ship => ship.Position).Distinct().Count());
    }

    [Fact]
    public void KeepsExactDirectionAfterFourThousandRotationsWithoutFloatingPointDrift()
    {
        var match = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            RotationStepRadians = Math.PI / 2,
            InitialVessels =
            [
                new VesselSeed(10, 1, new(2, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(4, 4), Math.PI, Fuel: 0)
            ]
        });

        for (var i = 0; i < 4000; i++)
        {
            match.Submit(CombatOrder.RotateClockwise(1, 10));
            match.ProcessNextCommand();
        }

        Assert.Equal(0d, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction);

        for (var i = 0; i < 4000; i++)
        {
            match.Submit(CombatOrder.RotateCounterClockwise(1, 10));
            match.ProcessNextCommand();
        }

        Assert.Equal(0d, match.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction);
    }
}
