using System.Collections.Concurrent;
using System.Threading.Channels;
using SpaceBattle2026.Core;

namespace SpaceBattle2026.Server;

internal sealed class GameReceiver
{
    private readonly int gameId;
    private readonly int[] players;
    private readonly Combat combat;
    private readonly int queueCapacity;
    private readonly GameCommandQueue queue = new();
    private readonly Dictionary<int, ChannelWriter<IServerMessage>> clients = new();
    private readonly ConcurrentDictionary<ChannelWriter<IServerMessage>, byte> viewers = new();
    private readonly List<AgentOrders> pending = [];
    private readonly Dictionary<(int PlayerId, Guid MessageId), AgentOrders> receipts = new();
    private GameSnapshot current;
    private TaskCompletionSource? idle;
    private bool scheduled;
    private Exception? failure;

    internal GameReceiver(int gameId, Combat combat, int firstPlayerId, int secondPlayerId, int queueCapacity = 128)
    {
        this.gameId = gameId;
        this.combat = combat;
        this.queueCapacity = queueCapacity;
        players = [firstPlayerId, secondPlayerId];
        current = new GameSnapshot(gameId, combat.Step, combat.GetSnapshot());
    }

    internal bool Includes(int playerId) => Array.IndexOf(players, playerId) >= 0;

    internal bool Connect(int playerId, ChannelWriter<IServerMessage> output)
    {
        if (failure is not null)
            return false;

        if (clients.TryGetValue(playerId, out var previous))
            previous.TryComplete();

        clients[playerId] = output;
        return output.TryWrite(current);
    }

    internal bool ConnectViewer(ChannelWriter<IServerMessage> output)
    {
        if (failure is not null)
            return false;

        viewers.TryAdd(output, 0);
        if (output.TryWrite(current))
            return true;

        viewers.TryRemove(output, out _);
        return false;
    }

    internal void DisconnectViewer(ChannelWriter<IServerMessage> output)
    {
        viewers.TryRemove(output, out _);
        output.TryComplete();
    }

    internal StreamInfo Describe() =>
        new(gameId, current.Step, current.Snapshot.Status.ToString(), players[0], players[1], current.Snapshot.WinnerPlayerId);

    internal StreamView View() => new(Describe(), current.Snapshot);

    internal OrdersReceipt Receive(AgentOrders message, ServerThread worker)
    {
        if (receipts.TryGetValue((message.PlayerId, message.MessageId), out var previous))
            return previous.ReplyToStep == message.ReplyToStep && previous.Orders.AsSpan().SequenceEqual(message.Orders)
                ? OrdersReceipt.Accepted(previous)
                : OrdersReceipt.Rejected(message, "messageIdConflict");

        if (failure is not null)
            return OrdersReceipt.Rejected(message, "gameUnavailable");

        if (combat.Status != CombatStatus.InProgress)
            return OrdersReceipt.Rejected(message, "gameFinished");

        if (message.ReplyToStep < combat.Step)
            return OrdersReceipt.Rejected(message, "staleReply", combat.Step);

        if (message.ReplyToStep > combat.Step)
            return OrdersReceipt.Rejected(message, "futureReply", combat.Step);

        if (pending.Exists(packet => packet.PlayerId == message.PlayerId))
            return OrdersReceipt.Rejected(message, "alreadySubmitted");

        // A packet that cannot fit on its own must be reduced before retrying.
        if (message.Orders.Length > queueCapacity)
            return OrdersReceipt.Rejected(message, "tooManyOrders");

        var remainingCapacity = Math.Max(0, queueCapacity - pending.Sum(packet => packet.Orders.Length));
        if (message.Orders.Length > remainingCapacity)
            return OrdersReceipt.Rejected(message, "roundQueueFull");

        pending.Add(message);
        receipts.Add((message.PlayerId, message.MessageId), message);
        if (pending.Count == players.Length)
        {
            foreach (var packet in pending)
            {
                foreach (var order in packet.Orders)
                {
                    queue.Enqueue(new ActionCommand(() =>
                    {
                        combat.Submit(order);
                        combat.ProcessNextCommand();
                    }));
                }
            }

            queue.Enqueue(new ActionCommand(Advance));
            scheduled = true;
            worker.Schedule(this);
        }

        return OrdersReceipt.Accepted(message);
    }

    internal Task WhenIdle()
    {
        if (!scheduled)
            return Task.CompletedTask;

        return (idle ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    }

    internal bool ExecuteQuantum(int limit, TimeSpan timeBudget)
    {
        try
        {
            if (queue.ExecuteQuantum(limit, timeBudget))
                return true;
        }
        catch (Exception error)
        {
            failure = error;
            DisconnectAll();
        }

        scheduled = false;
        var boundary = idle;
        idle = null;
        boundary?.SetResult();
        return false;
    }

    internal void DisconnectAll()
    {
        foreach (var output in clients.Values)
            output.TryComplete();

        clients.Clear();
        foreach (var viewer in viewers.Keys)
            viewer.TryComplete();

        viewers.Clear();
    }

    internal GameCheckpoint CaptureCheckpoint()
    {
        if (failure is not null)
            throw new InvalidOperationException($"Game {gameId} failed before it could be saved.", failure);

        return new GameCheckpoint(gameId, players[0], players[1], combat.CaptureCheckpoint(),
            receipts.Values.Select(packet => new PacketCheckpoint(packet.PlayerId, packet.ReplyToStep, packet.MessageId,
                packet.Orders.Select(OrderCommand.From).ToArray(), pending.Contains(packet))).ToArray());
    }

    internal static GameReceiver RestoreCheckpoint(GameCheckpoint checkpoint, int queueCapacity)
    {
        var game = new GameReceiver(checkpoint.GameId, Combat.RestoreCheckpoint(checkpoint.Battle),
            checkpoint.FirstPlayerId, checkpoint.SecondPlayerId, queueCapacity);
        foreach (var saved in checkpoint.Packets)
        {
            var packet = new AgentOrders(checkpoint.GameId, saved.PlayerId, saved.ReplyToStep, saved.MessageId,
                saved.Orders.Select(order => order.ToCombatOrder(saved.PlayerId)).ToArray());
            game.receipts.Add((packet.PlayerId, packet.MessageId), packet);
            if (saved.Pending)
                game.pending.Add(packet);
        }

        return game;
    }

    private void Advance()
    {
        combat.AdvanceStep();
        pending.Clear();
        current = new GameSnapshot(gameId, combat.Step, combat.GetSnapshot());
        foreach (var output in clients.Values)
        {
            if (!output.TryWrite(current))
                output.TryComplete();
        }

        foreach (var viewer in viewers.Keys)
        {
            if (viewer.TryWrite(current))
                continue;

            viewers.TryRemove(viewer, out _);
            viewer.TryComplete();
        }
    }
}
