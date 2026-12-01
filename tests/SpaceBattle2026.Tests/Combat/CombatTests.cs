using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class BattleTests
{
    [Fact]
    public void ProcessesOneOrderAtATimeInSubmissionOrder()
    {
        var match = new Combat(5, 5);
        var firstShip = match.AddShip(10, 1, new(0, 0), new(4, 4), 7);
        var secondShip = match.AddShip(20, 2, new(4, 0), new(-2, 1), 6);
        var firstOrder = new MovementOrder(1, 10);
        var secondOrder = new MovementOrder(2, 20);

        match.Submit(firstOrder);
        match.Submit(secondOrder);
        Assert.Equal(new IntVector(-2, 1), secondShip.Velocity);
        Assert.Equal(new IntVector(0, 0), firstShip.Position);
        Assert.Equal(new IntVector(4, 0), secondShip.Position);

        Assert.Equal((firstOrder, OrderResult.Executed), match.ProcessNextOrder());
        Assert.Equal((new IntVector(4, 4), 7), (firstShip.Position, firstShip.Fuel));
        Assert.Equal(new IntVector(4, 0), secondShip.Position);

        Assert.Equal((secondOrder, OrderResult.Executed), match.ProcessNextOrder());
        Assert.Equal((new IntVector(2, 1), 6), (secondShip.Position, secondShip.Fuel));

        Assert.Null(match.ProcessNextOrder());
        Assert.Equal(new IntVector(4, 4), firstShip.Position);
        Assert.Equal(new IntVector(2, 1), secondShip.Position);
    }

    [Fact]
    public void EmptyQueueLeavesShipInPlace()
    {
        var match = new Combat(5, 5, movementFuelCost: 2);
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 1), 3);

        Assert.Null(match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 3), (ship.Position, ship.Fuel));
    }

    [Theory]
    [InlineData(null, 2)]
    [InlineData(0, 2)]
    [InlineData(1, 2)]
    public void BattlesResolveTheSameMovementKeyWithSeparateFuelRules(int? firstCost, int secondCost)
    {
        var first = new Combat(5, 5, firstCost);
        var second = new Combat(5, 5, secondCost);
        var firstFuel = firstCost ?? 0;
        var firstShip = first.AddShip(10, 1, new(1, 1), new(-1, -1), firstFuel);
        var secondShip = second.AddShip(10, 1, new(1, 1), new(1, 2), 3);
        var order = new MovementOrder(1, 10);

        first.Submit(order);
        second.Submit(order);

        Assert.Equal((order, OrderResult.Executed), second.ProcessNextOrder());
        Assert.Equal((new IntVector(2, 3), 1), (secondShip.Position, secondShip.Fuel));
        Assert.Equal((new IntVector(1, 1), firstFuel), (firstShip.Position, firstShip.Fuel));

        Assert.Equal((order, OrderResult.Executed), first.ProcessNextOrder());
        Assert.Equal((new IntVector(0, 0), 0), (firstShip.Position, firstShip.Fuel));
    }

    [Fact]
    public void ScopeRequiresARegisteredCommandKey()
    {
        var scope = new MatchScope(new Arena(5, 5), null);
        var ship = new Vessel(1, new(1, 1), new(1, 0), 3);

        Assert.IsType<MacroCommand>(scope.Resolve<ICommand>("Movement", ship.Item));
        Assert.Throws<KeyNotFoundException>(() => scope.Resolve<ICommand>("movement", ship.Item));
    }

    [Fact]
    public void MoveAddsVelocityToThePositionOfAMovingObject()
    {
        var target = new MovingObject(new(1, 2), new(2, -1));
        ICommand move = new Move(target);

        move.Execute();

        Assert.Equal(new IntVector(3, 1), target.Position);
    }

    [Fact]
    public void RejectsAnOrderForAnotherPlayersShipAndContinuesTheQueue()
    {
        var match = new Combat(5, 5, movementFuelCost: 2);
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 0), 3);
        var foreignOrder = new MovementOrder(2, 10);
        var ownOrder = new MovementOrder(1, 10);

        match.Submit(foreignOrder);
        match.Submit(ownOrder);

        Assert.Equal((foreignOrder, OrderResult.ShipNotOwnedByPlayer), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 3), (ship.Position, ship.Fuel));
        Assert.Equal((ownOrder, OrderResult.Executed), match.ProcessNextOrder());
        Assert.Equal((new IntVector(2, 1), 1), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void RejectsAnOrderForAnUnknownShip()
    {
        var match = new Combat(5, 5);
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 1), 2);
        var order = new MovementOrder(1, 20);

        match.Submit(order);

        Assert.Equal((order, OrderResult.ShipNotFound), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 2), (ship.Position, ship.Fuel));
    }

    [Fact]
    public void RejectsMovementWithInsufficientFuel()
    {
        var match = new Combat(5, 5, movementFuelCost: 2);
        var ship = match.AddShip(10, 1, new(1, 1), new(1, 1), 1);
        var order = new MovementOrder(1, 10);

        match.Submit(order);

        Assert.Equal((order, OrderResult.InsufficientFuel), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 1), (ship.Position, ship.Fuel));
    }

    [Theory]
    [InlineData(-2, 0, 2)]
    [InlineData(3, 0, 2)]
    [InlineData(0, -2, 2)]
    [InlineData(0, 3, 2)]
    [InlineData(int.MaxValue, 0, 2)]
    [InlineData(3, 0, null)]
    public void RejectsMovementOutsideTheFieldAndPreservesPositionAndFuel(int dx, int dy, int? fuelCost)
    {
        var match = new Combat(4, 4, fuelCost);
        var ship = match.AddShip(10, 1, new(1, 1), new(dx, dy), 3);
        var order = new MovementOrder(1, 10);

        match.Submit(order);

        Assert.Equal((order, OrderResult.OutsideBattlefield), match.ProcessNextOrder());
        Assert.Equal((new IntVector(1, 1), 3), (ship.Position, ship.Fuel));
        Assert.Null(match.ProcessNextOrder());
    }

    [Theory]
    [InlineData(0, 5, null, "width")]
    [InlineData(5, -1, null, "height")]
    [InlineData(5, 5, -1, "movementFuelCost")]
    public void RejectsInvalidBattleConfiguration(int width, int height, int? fuelCost, string parameter)
    {
        Assert.Throws<ArgumentOutOfRangeException>(parameter, () => new Combat(width, height, fuelCost));
    }

    [Theory]
    [InlineData(-1, 1, 0, "position")]
    [InlineData(1, 1, -1, "fuel")]
    public void RejectsInvalidInitialShipState(int x, int y, int fuel, string parameter)
    {
        var match = new Combat(5, 5);

        Assert.Throws<ArgumentOutOfRangeException>(parameter,
            () => match.AddShip(10, 1, new(x, y), new(1, 1), fuel));
    }

    private sealed class MovingObject(IntVector position, IntVector velocity) : IMovingObject
    {
        public IntVector Position { get; set; } = position;
        public IntVector Velocity { get; } = velocity;
    }
}
