using System.Text.Json.Serialization;
using SpaceBattle2026.Core;

namespace SpaceBattle2026.Server;

internal sealed record AgentOrders(int GameId, int PlayerId, int ReplyToStep, Guid MessageId, CombatOrder[] Orders);

internal interface IServerMessage;

internal sealed record GameSnapshot(int GameId, int Step, CombatSnapshot Snapshot) : IServerMessage
{
    public string Type => "battleSnapshot";
}

internal sealed record OrdersReceipt(
    int GameId,
    int ReplyToStep,
    Guid MessageId,
    string Status,
    string? Reason = null,
    int? ExpectedReplyToStep = null) : IServerMessage
{
    public string Type => "ordersReceipt";

    internal static OrdersReceipt Accepted(AgentOrders message) =>
        new(message.GameId, message.ReplyToStep, message.MessageId, "accepted");

    internal static OrdersReceipt RetryLater(AgentOrders message) =>
        new(message.GameId, message.ReplyToStep, message.MessageId, "retryLater");

    internal static OrdersReceipt Rejected(AgentOrders message, string reason, int? expectedStep = null) =>
        new(message.GameId, message.ReplyToStep, message.MessageId, "rejected", reason, expectedStep);
}

internal readonly record struct OrderCommand(
    [property: JsonRequired] OrderKind Kind,
    [property: JsonRequired] int ShipId,
    int TankerShipId,
    int TransferAmount)
{
    internal static OrderCommand From(CombatOrder order) =>
        new(order.Kind, order.VesselId, order.TankerShipId, order.TransferAmount);

    internal CombatOrder ToCombatOrder(int playerId) => Kind switch
    {
        OrderKind.Move => CombatOrder.Move(playerId, ShipId),
        OrderKind.RotateClockwise => CombatOrder.RotateClockwise(playerId, ShipId),
        OrderKind.RotateCounterClockwise => CombatOrder.RotateCounterClockwise(playerId, ShipId),
        OrderKind.Fire => CombatOrder.Fire(playerId, ShipId),
        _ => CombatOrder.Refuel(playerId, ShipId, TankerShipId, TransferAmount)
    };
}


public sealed record StreamInfo(int GameId, int Step, string Status, int FirstPlayerId, int SecondPlayerId, int? WinnerPlayerId);

public sealed record StreamView(StreamInfo Info, CombatSnapshot Snapshot);
