using System.Threading.Channels;
using SpaceBattle2026.Core;

namespace SpaceBattle2026.Server;

public sealed class BattleServer : IDisposable
{
    private readonly ServerThread[] workers;
    private readonly Dispatcher dispatcher;
    private readonly int gameQueueCapacity;

    public BattleServer(int workerCount = 2, int commandQuantum = 8, int inboxCapacity = 1024,
        int gameQueueCapacity = 128, int quantumMilliseconds = 10)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(workerCount);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(commandQuantum);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(inboxCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gameQueueCapacity);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(quantumMilliseconds);

        this.gameQueueCapacity = gameQueueCapacity;
        workers = new ServerThread[workerCount];
        for (var index = 0; index < workers.Length; index++)
            workers[index] = new ServerThread(commandQuantum, inboxCapacity, quantumMilliseconds);

        dispatcher = new Dispatcher(workers);
    }

    public void AddGame(int gameId, CombatSettings config, int firstPlayerId, int secondPlayerId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(gameId);
        if (firstPlayerId == secondPlayerId)
            throw new ArgumentException("A battle requires two distinct players.", nameof(secondPlayerId));

        dispatcher.Register(gameId, new GameReceiver(gameId, new Combat(config), firstPlayerId, secondPlayerId, gameQueueCapacity));
    }

    public Task MigrateGameAsync(int gameId, int workerIndex)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(workerIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(workerIndex, workers.Length);
        return dispatcher.MoveAsync(gameId, workers[workerIndex]);
    }

    internal string? CheckAccess(int gameId, int playerId) => dispatcher.CheckAccess(gameId, playerId);

    internal Task<bool> Connect(int gameId, int playerId, ChannelWriter<IServerMessage> output) =>
        dispatcher.Connect(gameId, playerId, output);

    internal bool HasGame(int gameId) => dispatcher.HasGame(gameId);

    internal Task<bool> ConnectViewer(int gameId, ChannelWriter<IServerMessage> output) =>
        dispatcher.ConnectViewer(gameId, output);

    internal void DisconnectViewer(int gameId, ChannelWriter<IServerMessage> output) =>
        dispatcher.DisconnectViewer(gameId, output);

    internal StreamInfo[] ListStreams() => dispatcher.ListStreams();

    internal StreamView? FindStream(int gameId) => dispatcher.FindStream(gameId);

    internal Task<OrdersReceipt> Receive(AgentOrders message) => dispatcher.Receive(message);

    internal void Restore(GameCheckpoint[] saved)
    {
        foreach (var checkpoint in saved)
            dispatcher.Register(checkpoint.GameId, GameReceiver.RestoreCheckpoint(checkpoint, gameQueueCapacity));
    }

    internal Task StopAndSaveAsync(SnapshotStore store) => dispatcher.StopAsync(store);

    public void Dispose() => dispatcher.StopAsync(null).GetAwaiter().GetResult();
}
