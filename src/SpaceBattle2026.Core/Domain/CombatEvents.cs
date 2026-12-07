namespace SpaceBattle2026.Core;

public enum OrderKind
{
    Move,
    RotateClockwise,
    RotateCounterClockwise,
    Fire,
    Refuel
}

public readonly record struct CombatOrder
{
    private CombatOrder(int playerId, int shipId, OrderKind kind, int tankerShipId = 0, int transferAmount = 0)
    {
        PlayerId = playerId;
        VesselId = shipId;
        Kind = kind;
        TankerShipId = tankerShipId;
        TransferAmount = transferAmount;
    }

    public int PlayerId { get; }
    public int VesselId { get; }
    public OrderKind Kind { get; }
    public int TankerShipId { get; }
    public int TransferAmount { get; }

    public static CombatOrder Move(int playerId, int shipId) =>
        new(playerId, shipId, OrderKind.Move);

    public static CombatOrder RotateClockwise(int playerId, int shipId) =>
        new(playerId, shipId, OrderKind.RotateClockwise);

    public static CombatOrder RotateCounterClockwise(int playerId, int shipId) =>
        new(playerId, shipId, OrderKind.RotateCounterClockwise);

    public static CombatOrder Fire(int playerId, int shipId) =>
        new(playerId, shipId, OrderKind.Fire);

    public static CombatOrder Refuel(int playerId, int shipId, int tankerShipId, int amount) =>
        new(playerId, shipId, OrderKind.Refuel, tankerShipId, amount);
}

public readonly record struct OrderOutcome(CombatOrder Order, OrderResult Result)
{
    public bool Succeeded => Result == OrderResult.Executed;
}

public enum CombatEventKind
{
    BattleObjectsCreated,
    BattleStarted,
    OrderReceived,
    OrderRejected,
    ShipPositionChanged,
    ShipDirectionChanged,
    RocketFired,
    FuelTransferred,
    MeteoriteSpawned,
    MeteoriteMoved,
    CollisionDetected,
    ShipDisabled,
    WinnerDetermined,
    BattleDrawn
}

public sealed record CombatEvent(
    CombatEventKind Kind,
    int? PlayerId = null,
    int? VesselId = null,
    int? SecondaryShipId = null,
    int? ObjectId = null,
    IntVector? Position = null,
    int? Amount = null,
    OrderResult? RejectionReason = null);
