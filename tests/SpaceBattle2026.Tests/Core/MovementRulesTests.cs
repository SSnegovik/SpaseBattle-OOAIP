using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class MovementRulesTests
{
    private const string FuelBeforeMove = """["Commands.CheckFuel", "Commands.BurnFuel", "Commands.Move"]""";
    private const string MoveBeforeFuel = """["Commands.Move", "Commands.CheckFuel", "Commands.BurnFuel"]""";

    [Fact]
    public void BattlesInTheSameProcessExecuteTheirJsonOrder()
    {
        var first = new Combat(4, 4, 2, FuelBeforeMove);
        var second = new Combat(4, 4, 2, MoveBeforeFuel);
        var start = new IntVector(3, 3);
        var firstShip = first.AddShip(10, 1, start, new(1, 0), 1);
        var secondShip = second.AddShip(10, 1, start, new(1, 0), 1);
        var order = new MovementOrder(1, 10);
        first.Submit(order);
        second.Submit(order);

        Assert.Equal((order, OrderResult.OutsideBattlefield), second.ProcessNextOrder());
        Assert.Equal((order, OrderResult.InsufficientFuel), first.ProcessNextOrder());
        Assert.Equal((start, 1), (firstShip.Position, firstShip.Fuel));
        Assert.Equal((start, 1), (secondShip.Position, secondShip.Fuel));
    }

    [Fact]
    public void GeneratedMoveObservesFuelAlreadyBurnedAndTheMacroRestoresIt()
    {
        var scope = new MatchScope(new Arena(4, 4), 2, FuelBeforeMove);
        var ship = new Vessel(1, new(3, 3), new(0, 0), 3);
        var strategy = scope.Resolve<ICommand>("Ioc.Register", "IMovingObject.Velocity",
            (MatchScope.Factory)((_, args) =>
            {
                var current = (IGameItem)args[0];
                Assert.Equal(1, current.GetValue(nameof(Vessel.Fuel)));
                Assert.Equal(3, ship.Fuel);
                return new IntVector(1, 0);
            }));
        strategy.Execute();

        var movement = scope.Resolve<ICommand>("Movement", ship.Item);
        Assert.Throws<OutsideBattlefieldException>(movement.Execute);
        Assert.Equal((new IntVector(3, 3), 3), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void MoveBeforeFuelCheckIsRolledBackWhenFuelIsInsufficient()
    {
        var match = new Combat(4, 4, 2, MoveBeforeFuel);
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 0), 1);
        var order = new MovementOrder(1, 10);
        match.Submit(order);

        Assert.Equal((order, OrderResult.InsufficientFuel), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 1), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void BurnFuelOnItsOwnRejectsAnInsufficientBalance()
    {
        var match = new Combat(4, 4, 2, """["Commands.BurnFuel", "Commands.Move"]""");
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 0), 1);
        var order = new MovementOrder(1, 10);
        match.Submit(order);

        Assert.Equal((order, OrderResult.InsufficientFuel), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 1), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void GeneratedAdapterUsesTheNamedPositionDependenciesAndLiveVelocityStrategy()
    {
        var scope = new MatchScope(new Arena(5, 5), null);
        var item = new StateBag();
        item.SetValue("Position", new IntVector(1, 2));
        item.SetValue("Direction", Math.PI / 2);
        item.SetValue("Speed", 2d);
        var adapter = scope.Resolve<IMovingObjectAdapterFactory>("IMovingObject.AdapterFactory").Create(item);

        Assert.Equal(new IntVector(1, 2), scope.Resolve<IntVector>("IMovingObject.Position", item));
        var setPosition = scope.Resolve<ICommand>("IMovingObject.Position.Set", item, new IntVector(3, 4));
        Assert.Equal(new IntVector(1, 2), adapter.Position);
        setPosition.Execute();
        Assert.Equal(new IntVector(3, 4), adapter.Position);
        adapter.Position = new IntVector(0, 1);
        Assert.Equal(new IntVector(0, 1), item.GetValue("Position"));

        Assert.Equal(new IntVector(0, 2), adapter.Velocity);
        item.SetValue("Direction", Math.PI);
        item.SetValue("Speed", 3d);
        Assert.Equal(new IntVector(-3, 0), adapter.Velocity);
        var rotatable = scope.Resolve<IRotatableObjectAdapterFactory>("IRotatableObject.AdapterFactory").Create(item);
        Assert.Equal(Math.PI, rotatable.Direction);
    }

    [Fact]
    public void GeneralMacroFactoryLooksUpTheProvidedRuleName()
    {
        var scope = new MatchScope(new Arena(5, 5), null);
        var ship = new Vessel(1, new(1, 1), new(1, 0), 0);
        var registration = scope.Resolve<ICommand>("Ioc.Register", "Advance.config",
            (MatchScope.Factory)((_, _) => new[] { "Commands.Move" }));

        Assert.Throws<KeyNotFoundException>(() => scope.Resolve<ICommand>("MacroCommand", ship.Item, "Advance"));
        registration.Execute();
        scope.Resolve<ICommand>("MacroCommand", ship.Item, "Advance").Execute();

        Assert.Equal(new IntVector(2, 1), ship.Position);
    }

    [Fact]
    public void ReusesCommandAndAdapterForSameObjectAndRuleWhileReadingLiveState()
    {
        var scope = new MatchScope(new Arena(6, 6), 2);
        var ship = new Vessel(1, new(1, 1), new(1, 0), 5);
        var adapterCreations = 0;

        var defaultFactory = scope.Resolve<IMovingObjectAdapterFactory>("IMovingObject.AdapterFactory");
        scope.Register("IMovingObject.AdapterFactory", (_, _) =>
            new CountingMovingObjectAdapterFactory(defaultFactory, () => adapterCreations++));

        var first = scope.Resolve<ICommand>("Movement", ship.Item);
        first.Execute();
        Assert.Equal((new IntVector(2, 1), 3), (ship.Position, ship.Fuel));

        ship.Item.SetValue("Direction", Math.PI / 2);
        ship.Item.SetValue("Speed", 2d);
        var second = scope.Resolve<ICommand>("Movement", ship.Item);
        Assert.Same(first, second);
        second.Execute();
        Assert.Equal((new IntVector(2, 3), 1), (ship.Position, ship.Fuel));

        var third = scope.Resolve<ICommand>("Movement", ship.Item);
        Assert.Same(first, third);
        Assert.Throws<InsufficientFuelException>(third.Execute);
        Assert.Equal((new IntVector(2, 3), 1), (ship.Position, ship.Fuel));
        Assert.Equal(1, adapterCreations);

        var otherShip = new Vessel(2, new(0, 0), new(1, 0), 4);
        var otherShipCommand = scope.Resolve<ICommand>("Movement", otherShip.Item);
        Assert.NotSame(first, otherShipCommand);
        Assert.Equal(2, adapterCreations);

        scope.Register("Advance.config", (_, _) => new[] { "Commands.Move" });
        var advanceCommand = scope.Resolve<ICommand>("MacroCommand", ship.Item, "Advance");
        Assert.NotSame(first, advanceCommand);
        advanceCommand.Execute();
        Assert.Equal((new IntVector(2, 5), 1), (ship.Position, ship.Fuel));

        var otherScope = new MatchScope(new Arena(6, 6), null);
        var otherBattleCommand = otherScope.Resolve<ICommand>("Movement", ship.Item);
        Assert.NotSame(first, otherBattleCommand);
        Assert.Throws<OutsideBattlefieldException>(otherBattleCommand.Execute);
        Assert.Equal((new IntVector(2, 5), 1), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void RepeatedBattleOrdersReadCurrentStateAndIsolateShipsAndBattles()
    {
        var fueledBattle = new Combat(5, 5, movementFuelCost: 2);
        var freeBattle = new Combat(5, 5, movementFuelCost: null);

        var firstShip = fueledBattle.AddShip(10, 1, new(0, 0), new(1, 0), 5);
        var secondShip = fueledBattle.AddShip(20, 2, new(4, 4), new(0, -1), 2);
        var freeShip = freeBattle.AddShip(10, 1, new(0, 0), new(1, 0), 0);

        var firstOrder = new MovementOrder(1, 10);
        var secondOrder = new MovementOrder(2, 20);

        fueledBattle.Submit(firstOrder);
        fueledBattle.Submit(secondOrder);
        fueledBattle.Submit(firstOrder);
        fueledBattle.Submit(firstOrder);
        freeBattle.Submit(firstOrder);
        freeBattle.Submit(firstOrder);

        Assert.Equal((firstOrder, OrderResult.Executed), fueledBattle.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 0), 3), (firstShip.Position, firstShip.Fuel));

        Assert.Equal((secondOrder, OrderResult.Executed), fueledBattle.ProcessNextOrder());
        Assert.Equal((new IntVector(4, 3), 0), (secondShip.Position, secondShip.Fuel));

        firstShip.Item.SetValue("Direction", Math.PI / 2);
        firstShip.Item.SetValue("Speed", 2d);
        Assert.Equal((firstOrder, OrderResult.Executed), fueledBattle.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 2), 1), (firstShip.Position, firstShip.Fuel));

        Assert.Equal((firstOrder, OrderResult.InsufficientFuel), fueledBattle.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 2), 1), (firstShip.Position, firstShip.Fuel));

        Assert.Equal((firstOrder, OrderResult.Executed), freeBattle.ProcessNextOrder());
        Assert.Equal((firstOrder, OrderResult.Executed), freeBattle.ProcessNextOrder());
        Assert.Equal((new IntVector(2, 0), 0), (freeShip.Position, freeShip.Fuel));
    }

    private sealed class CountingMovingObjectAdapterFactory(IMovingObjectAdapterFactory inner, Action onCreate)
        : IMovingObjectAdapterFactory
    {
        public IMovingObject Create(IGameItem item)
        {
            onCreate();
            return inner.Create(item);
        }
    }

    [Theory]
    [InlineData("[", "JSON array")]
    [InlineData("{}", "JSON array")]
    [InlineData("null", "exactly one")]
    [InlineData("[]", "exactly one")]
    [InlineData("[null]", "unknown operation 'null'")]
    [InlineData("""["Commands.Move", "Commands.Unknown"]""", "unknown operation 'Commands.Unknown'")]
    [InlineData("""["Ioc.Register", "Commands.Move"]""", "unknown operation 'Ioc.Register'")]
    [InlineData("""["Commands.Move", "Commands.Move"]""", "exactly one")]
    [InlineData("""["Commands.Move", "Commands.CheckFuel"]""", "requires a fuel cost")]
    [InlineData("""["Commands.Move", "Commands.BurnFuel"]""", "requires a fuel cost")]
    public void RejectsInvalidRulesAtBattleCreation(string json, string reason)
    {
        var error = Assert.Throws<FormatException>(() => new Combat(5, 5, movementJson: json));

        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void ReplacesBoundaryStrategyInScopeWithoutModifyingMove()
    {
        var scope = new MatchScope(new Arena(4, 4), null);
        scope.Register("IMovingObject.Position.Set", (_, args) => new ActionCommand(() =>
        {
            var raw = (IntVector)args[1];
            var wrapped = new IntVector(((raw.X % 4) + 4) % 4, ((raw.Y % 4) + 4) % 4);
            ((IGameItem)args[0]).SetValue(nameof(IMovingObject.Position), wrapped);
        }));

        var item = new StateBag();
        item.SetValue("Position", new IntVector(3, 1));
        item.SetValue("Direction", 0d);
        item.SetValue("Speed", 2d);

        scope.Resolve<ICommand>("Movement", item).Execute();

        Assert.Equal(new IntVector(1, 1), item.GetValue("Position"));
    }

    [Fact]
    public void SupportsJsonFuelRulesForRotationAtomicReverseFireAndCustomCollisionStrategy()
    {
        var rotationFuelBattle = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            MovementFuelCost = 2,
            RuleConfigs = new Dictionary<string, string>
            {
                ["RotateClockwise"] = """["Commands.CheckFuel", "Commands.BurnFuel", "Commands.RotateClockwise"]"""
            },
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 2),
                new VesselSeed(20, 2, new(4, 4), Math.PI, Fuel: 2)
            ]
        });

        rotationFuelBattle.Submit(CombatOrder.RotateClockwise(1, 10));
        rotationFuelBattle.Submit(CombatOrder.RotateClockwise(1, 10));
        Assert.True(rotationFuelBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.Equal((-Math.PI / 2, 0),
            (rotationFuelBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction,
                rotationFuelBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Fuel));

        var failedRotate = rotationFuelBattle.ProcessNextCommand()!.Value;
        Assert.Equal(OrderResult.InsufficientFuel, failedRotate.Result);
        Assert.Equal(-Math.PI / 2, rotationFuelBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Direction);

        var reverseFireBattle = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            MissileAmmoCost = 1,
            RuleConfigs = new Dictionary<string, string>
            {
                ["Fire"] = """["Commands.LaunchMissile", "Commands.ConsumeMissile"]"""
            },
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 1), 0d, Fuel: 0, Missiles: 1),
                new VesselSeed(20, 2, new(4, 4), Math.PI, Fuel: 0, Missiles: 0)
            ]
        });

        reverseFireBattle.Submit(CombatOrder.Fire(1, 10));
        reverseFireBattle.Submit(CombatOrder.Fire(1, 10));
        Assert.True(reverseFireBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.Single(reverseFireBattle.GetSnapshot().Missiles);
        Assert.Equal(0, reverseFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Missiles);

        var atomicFail = reverseFireBattle.ProcessNextCommand()!.Value;
        Assert.Equal(OrderResult.InsufficientRockets, atomicFail.Result);
        Assert.Single(reverseFireBattle.GetSnapshot().Missiles);
        Assert.Equal(0, reverseFireBattle.GetSnapshot().Vessels.Single(s => s.VesselId == 10).Missiles);

        var recordedCollisions = new List<int[]>();
        var customCollisionBattle = new Combat(new CombatSettings
        {
            Width = 5,
            Height = 5,
            HullCollisionRuleKey = "Collisions.Vessel.RecordOnly",
            CollisionStrategies = new Dictionary<string, Func<IReadOnlyList<Vessel>, ICommand>>
            {
                ["Collisions.Vessel.RecordOnly"] = colliding => new ActionCommand(() =>
                    recordedCollisions.Add(colliding.Select(s => s.Id).OrderBy(id => id).ToArray()))
            },
            InitialVessels =
            [
                new VesselSeed(10, 1, new(1, 2), 0d, Fuel: 0),
                new VesselSeed(20, 2, new(3, 2), Math.PI, Fuel: 0)
            ]
        });

        customCollisionBattle.Submit(CombatOrder.Move(1, 10));
        customCollisionBattle.Submit(CombatOrder.Move(2, 20));
        Assert.True(customCollisionBattle.ProcessNextCommand()!.Value.Succeeded);
        Assert.True(customCollisionBattle.ProcessNextCommand()!.Value.Succeeded);
        customCollisionBattle.AdvanceStep();

        Assert.Equal([10, 20], Assert.Single(recordedCollisions));
        Assert.All(customCollisionBattle.GetSnapshot().Vessels, ship => Assert.True(ship.IsActive));
    }

    [Fact]
    public void RejectsInvalidJsonForFireAndCollisionRules()
    {
        Assert.Throws<FormatException>(() => new Combat(new CombatSettings
        {
            MissileAmmoCost = null,
            RuleConfigs = new Dictionary<string, string>
            {
                ["Fire"] = """["Commands.ConsumeMissile", "Commands.LaunchMissile"]"""
            }
        }));

        Assert.Throws<FormatException>(() => new Combat(new CombatSettings
        {
            RuleConfigs = new Dictionary<string, string>
            {
                ["Collisions.Vessel"] = "[]"
            }
        }));

        Assert.Throws<FormatException>(() => new Combat(new CombatSettings
        {
            HullCollisionRuleKey = "Collisions.Vessel.Unknown"
        }));
    }
}
