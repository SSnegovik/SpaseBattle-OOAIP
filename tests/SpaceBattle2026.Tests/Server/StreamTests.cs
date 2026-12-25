using System.Net;
using System.Net.Http.Headers;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle2026.Core;
using SpaceBattle2026.Server;

namespace SpaceBattle2026.Tests;

public sealed class StreamTests
{
    [Fact]
    public async Task ViewerReceivesInitialSnapshotAndLiveUpdates()
    {
        using var server = new BattleServer(commandQuantum: 1);
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        await using var host = await StartHost(server);
        using var token = new CancellationTokenSource(ServerQueueTests.Timeout);

        using var viewer = await ConnectStream(host, "1", token.Token);
        var initial = await Read(viewer, token.Token);
        Assert.Equal("battleSnapshot", initial.GetProperty("type").GetString());
        Assert.Equal(0, initial.GetProperty("step").GetInt32());

        using var first = await ConnectAgent(host, "first", token.Token);
        using var second = await ConnectAgent(host, "second", token.Token);
        await Read(first, token.Token);
        await Read(second, token.Token);
        await Send(first, Orders(1, 0, 10), token.Token);
        await Send(second, Orders(1, 0, 20), token.Token);
        await Read(first, token.Token);
        await Read(second, token.Token);

        var update = await Read(viewer, token.Token);
        Assert.Equal("battleSnapshot", update.GetProperty("type").GetString());
        Assert.Equal(1, update.GetProperty("step").GetInt32());
        Assert.Equal(2, update.GetProperty("snapshot").GetProperty("vessels")[0].GetProperty("position").GetProperty("x").GetInt32());

        await Close(viewer, token.Token);
        await Send(first, Orders(1, 1, 10), token.Token);
        await Send(second, Orders(1, 1, 20), token.Token);
        Assert.Equal(2, (await ReadStep(second, 2, token.Token)).GetProperty("step").GetInt32());
    }

    [Fact]
    public async Task ViewerCanSendTextAndCloseWhileBattleContinues()
    {
        using var server = new BattleServer(commandQuantum: 1);
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        await using var host = await StartHost(server);
        using var token = new CancellationTokenSource(ServerQueueTests.Timeout);

        using var viewer = await ConnectStream(host, "1", token.Token);
        Assert.Equal(0, (await Read(viewer, token.Token)).GetProperty("step").GetInt32());
        await Send(viewer, "ping", token.Token);
        await Send(viewer, "pong", token.Token);
        await viewer.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token.Token);
        using var second = await ConnectStream(host, "1", token.Token);
        Assert.Equal(0, (await Read(second, token.Token)).GetProperty("step").GetInt32());
    }

    [Fact]
    public async Task StreamEndpointsListGamesAndExposeCurrentSnapshot()
    {
        using var server = new BattleServer(commandQuantum: 1);
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        await using var host = await StartHost(server);
        using var token = new CancellationTokenSource(ServerQueueTests.Timeout);
        using var http = new HttpClient();

        var list = JsonDocument.Parse(await http.GetStringAsync(host.Urls.Single() + "/streams", token.Token)).RootElement;
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(1, list[0].GetProperty("gameId").GetInt32());
        Assert.Equal(0, list[0].GetProperty("step").GetInt32());
        Assert.Equal("InProgress", list[0].GetProperty("status").GetString());
        Assert.Equal(1, list[0].GetProperty("firstPlayerId").GetInt32());
        Assert.Equal(2, list[0].GetProperty("secondPlayerId").GetInt32());
        Assert.Equal(JsonValueKind.Null, list[0].GetProperty("winnerPlayerId").ValueKind);

        var view = JsonDocument.Parse(await http.GetStringAsync(host.Urls.Single() + "/streams/1", token.Token)).RootElement;
        Assert.Equal(1, view.GetProperty("info").GetProperty("gameId").GetInt32());
        Assert.Equal(0, view.GetProperty("snapshot").GetProperty("step").GetInt32());

        await server.Receive(Packet(1, 1, 0, CombatOrder.Move(1, 10)));
        await server.Receive(Packet(1, 2, 0, CombatOrder.Move(2, 20)));
        var updated = JsonDocument.Parse(await http.GetStringAsync(host.Urls.Single() + "/streams/1", token.Token)).RootElement;
        Assert.Equal(1, updated.GetProperty("info").GetProperty("step").GetInt32());

        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(host.Urls.Single() + "/streams/99", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(host.Urls.Single() + "/streams/abc", token.Token)).StatusCode);
    }

    [Fact]
    public async Task StreamEndpointValidatesRequestAndGameState()
    {
        var server = new BattleServer();
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        await using var host = await StartHost(server);
        using var token = new CancellationTokenSource(ServerQueueTests.Timeout);
        using var http = new HttpClient();

        Assert.Equal(HttpStatusCode.BadRequest, (await http.GetAsync(new Uri(host.Urls.Single() + "/stream"), token.Token)).StatusCode);
        await ExpectStreamHandshake(host, "/stream", HttpStatusCode.BadRequest, token.Token);
        await ExpectStreamHandshake(host, "/stream?gameId=x", HttpStatusCode.BadRequest, token.Token);
        await ExpectStreamHandshake(host, "/stream?gameId=99", HttpStatusCode.NotFound, token.Token);

        using var viewer = await ConnectStream(host, "1", token.Token);
        Assert.Equal(0, (await Read(viewer, token.Token)).GetProperty("step").GetInt32());

        var stopped = new BattleServer();
        stopped.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        stopped.Dispose();
        await using var second = await StartHost(stopped);
        await ExpectStreamHandshake(second, "/stream?gameId=1", HttpStatusCode.ServiceUnavailable, token.Token);
    }

    [Fact]
    public async Task SlowViewerIsDroppedWithoutBlockingTheBattle()
    {
        using var server = new BattleServer();
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        var slow = Channel.CreateBounded<IServerMessage>(1);
        var active = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(await server.ConnectViewer(1, slow.Writer));
        Assert.True(await server.ConnectViewer(1, active.Writer));
        Assert.Equal(0, ((GameSnapshot)await active.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);

        await server.Receive(Packet(1, 1, 0, CombatOrder.Move(1, 10)));
        await server.Receive(Packet(1, 2, 0, CombatOrder.Move(2, 20)));
        Assert.Equal(1, ((GameSnapshot)await active.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
        Assert.Equal(0, ((GameSnapshot)await slow.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
        await slow.Reader.Completion.WaitAsync(ServerQueueTests.Timeout);
    }

    [Fact]
    public async Task ViewerDisconnectCompletesChannelAndKeepsGameStreamable()
    {
        using var server = new BattleServer();
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        var first = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(await server.ConnectViewer(1, first.Writer));
        Assert.Equal(0, ((GameSnapshot)await first.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
        server.DisconnectViewer(1, first.Writer);
        await first.Reader.Completion.WaitAsync(ServerQueueTests.Timeout);
        var second = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(await server.ConnectViewer(1, second.Writer));
        Assert.Equal(0, ((GameSnapshot)await second.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
    }

    [Fact]
    public async Task StreamRegistryRejectsFullAndFaultedGames()
    {
        using var server = new BattleServer();
        server.AddGame(1, ServerQueueTests.NewGame(), 1, 2);
        var full = Channel.CreateBounded<IServerMessage>(1);
        Assert.True(full.Writer.TryWrite(new GameSnapshot(1, 0, new Combat(ServerQueueTests.NewGame()).GetSnapshot())));
        Assert.False(await server.ConnectViewer(1, full.Writer));
        Assert.False(server.HasGame(2));

        using var worker = new ServerThread(2, 16);
        var battle = new Combat(ServerQueueTests.NewGame());
        var faulted = new GameReceiver(2, battle, 1, 2);
        battle.EventRecorded += _ => throw new InvalidOperationException("Simulated game error");
        var failed = Channel.CreateUnbounded<IServerMessage>();
        var sink = Channel.CreateUnbounded<IServerMessage>();
        var viewer = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(await worker.Invoke(() =>
        {
            faulted.Connect(1, failed.Writer);
            faulted.Connect(2, sink.Writer);
            return faulted.ConnectViewer(viewer.Writer);
        }, false));
        Assert.Equal(0, ((GameSnapshot)await viewer.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
        Assert.Equal(0, ((GameSnapshot)await failed.Reader.ReadAsync().AsTask().WaitAsync(ServerQueueTests.Timeout)).Step);
        Assert.True(await worker.Invoke(() =>
        {
            faulted.Receive(Packet(2, 1, 0, CombatOrder.Move(1, 10)), worker);
            faulted.Receive(Packet(2, 2, 0, CombatOrder.Move(2, 20)), worker);
            return true;
        }, false));

        await failed.Reader.Completion.WaitAsync(ServerQueueTests.Timeout);
        await viewer.Reader.Completion.WaitAsync(ServerQueueTests.Timeout);
        var rejected = Channel.CreateUnbounded<IServerMessage>();
        Assert.False(await worker.Invoke(() => faulted.ConnectViewer(rejected.Writer), true));
        Assert.Equal("InProgress", faulted.Describe().Status);
        Assert.Equal(2, faulted.View().Info.GameId);
    }

    private static async Task<WebApplication> StartHost(BattleServer server)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var host = builder.Build();
        host.Use(async (context, next) =>
        {
            if (AuthenticationHeaderValue.TryParse(context.Request.Headers.Authorization, out var header)
                && header.Parameter is { } token)
            {
                var player = token switch { "first" => "1", "second" => "2", _ => null };
                if (player is not null)
                    context.User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, player)], "test"));
            }

            await next(context);
        });
        host.UseWebSockets();
        host.MapStreams(server, new ArenaService(turnDelayMilliseconds: 0, startDelayMilliseconds: 0));
        host.MapBattleWebSockets(server);
        await host.StartAsync();
        return host;
    }

    private static ClientWebSocket AgentSocket(string player)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", $"Bearer {player}");
        socket.Options.CollectHttpResponseDetails = true;
        return socket;
    }

    private static async Task<ClientWebSocket> ConnectAgent(WebApplication host, string player, CancellationToken token)
    {
        var socket = AgentSocket(player);
        await socket.ConnectAsync(new UriBuilder(host.Urls.Single()) { Scheme = "ws", Path = "/ws", Query = "gameId=1" }.Uri, token);
        return socket;
    }

    private static async Task<ClientWebSocket> ConnectStream(WebApplication host, string gameId, CancellationToken token)
    {
        var socket = new ClientWebSocket();
        socket.Options.CollectHttpResponseDetails = true;
        await socket.ConnectAsync(StreamUri(host, "/stream", gameId), token);
        return socket;
    }

    private static async Task ExpectStreamHandshake(WebApplication host, string pathAndQuery, HttpStatusCode expected, CancellationToken token)
    {
        using var socket = new ClientWebSocket { Options = { CollectHttpResponseDetails = true } };
        await Assert.ThrowsAsync<WebSocketException>(() => socket.ConnectAsync(StreamUri(host, pathAndQuery, null), token));
        Assert.Equal(expected, socket.HttpStatusCode);
    }

    private static Uri StreamUri(WebApplication host, string pathAndQuery, string? gameId)
    {
        var question = pathAndQuery.IndexOf('?');
        var path = question < 0 ? pathAndQuery : pathAndQuery[..question];
        var query = gameId is null
            ? question < 0 ? null : pathAndQuery[(question + 1)..]
            : $"gameId={gameId}";
        return new UriBuilder(host.Urls.Single()) { Scheme = "ws", Path = path, Query = query }.Uri;
    }

    private static string Orders(int gameId, int step, int shipId) =>
        $$"""{"type":"orders","gameId":{{gameId}},"replyToStep":{{step}},"messageId":"{{Guid.NewGuid()}}","orders":[{"kind":"Move","shipId":{{shipId}}}]}""";

    private static AgentOrders Packet(int game, int player, int step, params CombatOrder[] orders) =>
        ServerQueueTests.Packet(game, player, step, orders);

    private static Task Send(ClientWebSocket socket, string json, CancellationToken token) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(json).AsMemory(), WebSocketMessageType.Text, true, token).AsTask();

    private static Task Close(ClientWebSocket socket, CancellationToken token) =>
        socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);

    private static async Task<JsonElement> ReadStep(ClientWebSocket socket, int step, CancellationToken token)
    {
        while (true)
        {
            var message = await Read(socket, token);
            if (message.GetProperty("type").GetString() == "battleSnapshot" && message.GetProperty("step").GetInt32() == step)
                return message;
        }
    }

    private static async Task<JsonElement> Read(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[4096];
        using var message = new MemoryStream();
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), token);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        using var json = JsonDocument.Parse(message.ToArray());
        return json.RootElement.Clone();
    }
}
