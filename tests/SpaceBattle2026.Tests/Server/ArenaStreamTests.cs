using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle2026.Server;

namespace SpaceBattle2026.Tests;

[Collection("Arena")]
public sealed class ArenaStreamTests
{
    private const string HunterProgram = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;
        public sealed class HunterProgram : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.Where(v => v.PlayerId == playerId && v.IsActive).OrderBy(v => v.VesselId).First();
                var target = snapshot.Vessels.Where(v => v.PlayerId != playerId && v.IsActive)
                    .OrderBy(v => Math.Abs(v.Position.X - ship.Position.X) + Math.Abs(v.Position.Y - ship.Position.Y)).FirstOrDefault();
                if (target is null) return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                var dx = target.Position.X - ship.Position.X;
                var dy = target.Position.Y - ship.Position.Y;
                var horizontal = ship.Velocity.X != 0;
                var along = horizontal ? dx : dy;
                var across = horizontal ? dy : dx;
                var speed = horizontal ? ship.Velocity.X : ship.Velocity.Y;
                var toward = along != 0 && Math.Sign(along) == Math.Sign(speed);
                if (!toward) return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                if (across == 0 && ship.Missiles > 0) return [CombatOrder.Fire(playerId, ship.VesselId)];
                return [CombatOrder.Move(playerId, ship.VesselId)];
            }
        }
        """;

    private const string GuardProgram = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;
        public sealed class GuardProgram : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.Where(v => v.PlayerId == playerId && v.IsActive).OrderBy(v => v.VesselId).First();
                return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
            }
        }
        """;

    [Fact]
    public async Task LiveArenaBattleAppearsInStreamsAndDeliversUpdates()
    {
        var arena = new ArenaService(startDelayMilliseconds: 100, turnDelayMilliseconds: 60);
        using var server = new BattleServer();
        await using var host = await StartHost(server, arena);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var http = new HttpClient();
        var address = host.Urls.Single();
        var first = await ReadJson(await http.PostAsync(address + "/api/register",
            new StringContent("""{"login":"watcher-one","password":"secret"}""", Encoding.UTF8, "application/json"), token.Token));
        var second = await ReadJson(await http.PostAsync(address + "/api/register",
            new StringContent("""{"login":"watcher-two","password":"secret"}""", Encoding.UTF8, "application/json"), token.Token));
        var firstToken = first.GetProperty("token").GetString()!;
        var secondToken = second.GetProperty("token").GetString()!;
        var firstVersion = await Upload(http, address, firstToken, HunterProgram, token.Token);
        var secondVersion = await Upload(http, address, secondToken, GuardProgram, token.Token);

        var firstBattle = http.PostAsync(address + "/api/battle",
            new StringContent($$"""{"token":"{{firstToken}}","scenarioId":"duel","versionId":{{firstVersion}}}""", Encoding.UTF8, "application/json"), token.Token);
        await Task.Delay(200, token.Token);
        var before = await ReadJson(await http.GetAsync(address + "/streams", token.Token));
        Assert.DoesNotContain(before.EnumerateArray(), item => item.GetProperty("gameId").GetInt32() >= ArenaService.StreamIdOffset);

        var secondBattle = http.PostAsync(address + "/api/battle",
            new StringContent($$"""{"token":"{{secondToken}}","scenarioId":"duel","versionId":{{secondVersion}}}""", Encoding.UTF8, "application/json"), token.Token);
        int streamId = 0;
        for (var attempt = 0; attempt < 2000 && streamId == 0; attempt++)
        {
            var list = await ReadJson(await http.GetAsync(address + "/streams", token.Token));
            foreach (var item in list.EnumerateArray())
            {
                if (item.GetProperty("gameId").GetInt32() >= ArenaService.StreamIdOffset)
                    streamId = item.GetProperty("gameId").GetInt32();
            }

            if (streamId == 0)
                await Task.Delay(25, token.Token);
        }

        Assert.True(streamId >= ArenaService.StreamIdOffset);
        var view = await ReadJson(await http.GetAsync(address + "/streams/" + streamId, token.Token));
        Assert.Equal(streamId, view.GetProperty("info").GetProperty("gameId").GetInt32());

        using var socket = new ClientWebSocket();
        await socket.ConnectAsync(new UriBuilder(address) { Scheme = "ws", Path = "/stream", Query = "gameId=" + streamId }.Uri, token.Token);
        var lastFrame = await Read(socket, token.Token);
        Assert.Equal("battleSnapshot", lastFrame.GetProperty("type").GetString());
        var firstStep = lastFrame.GetProperty("step").GetInt32();
        while (lastFrame.GetProperty("step").GetInt32() == firstStep)
            lastFrame = await Read(socket, token.Token);
        Assert.True(lastFrame.GetProperty("step").GetInt32() > firstStep);
        while (true)
        {
            var next = await ReadOrNull(socket, token.Token);
            if (next is null)
                break;

            lastFrame = next.Value;
        }

        Assert.Equal("Won", lastFrame.GetProperty("snapshot").GetProperty("status").GetString());
        await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token.Token);

        var firstBody = await ReadJson(await firstBattle.WaitAsync(token.Token));
        var secondBody = await ReadJson(await secondBattle.WaitAsync(token.Token));
        Assert.True(firstBody.GetProperty("finished").GetBoolean());
        Assert.Equal(firstBody.GetProperty("matchId").GetInt32(), secondBody.GetProperty("matchId").GetInt32());
        var afterList = await ReadJson(await http.GetAsync(address + "/streams", token.Token));
        Assert.DoesNotContain(afterList.EnumerateArray(), item => item.GetProperty("gameId").GetInt32() == streamId);
        var finishedView = await ReadJson(await http.GetAsync(address + "/streams/" + streamId, token.Token));
        Assert.Equal("Won", finishedView.GetProperty("info").GetProperty("status").GetString());

        var finishedChannel = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(arena.ConnectViewer(streamId, finishedChannel.Writer));
        Assert.True(finishedChannel.Reader.TryRead(out _));
        await finishedChannel.Reader.Completion.WaitAsync(token.Token);
    }

    [Fact]
    public async Task SlowArenaViewerIsDroppedAndStreamRegistryValidatesIds()
    {
        var arena = new ArenaService(startDelayMilliseconds: 0, turnDelayMilliseconds: 30);
        var first = arena.Register("slow-one", "secret");
        var second = arena.Register("slow-two", "secret");
        var firstRevision = arena.Upload(first.Token, HunterProgram);
        var secondRevision = arena.Upload(second.Token, GuardProgram);
        Assert.False(arena.HasStream(ArenaService.StreamIdOffset + 999));
        var unknownChannel = Channel.CreateUnbounded<IServerMessage>();
        Assert.False(arena.ConnectViewer(ArenaService.StreamIdOffset + 999, unknownChannel.Writer));
        arena.DisconnectViewer(ArenaService.StreamIdOffset + 999, unknownChannel.Writer);
        Assert.Null(arena.FindStream(ArenaService.StreamIdOffset + 999));

        var waiting = arena.BattleAsync(first.Token, "duel", firstRevision.VersionId);
        var battle = Task.Run(() => arena.BattleAsync(second.Token, "duel", secondRevision.VersionId));
        int streamId = 0;
        for (var attempt = 0; attempt < 2000 && streamId == 0; attempt++)
        {
            if (arena.Streams().Length > 0)
                streamId = arena.Streams()[0].GameId;
            else
                await Task.Delay(10);
        }

        Assert.True(streamId >= ArenaService.StreamIdOffset);
        var slow = Channel.CreateBounded<IServerMessage>(1);
        Assert.True(arena.ConnectViewer(streamId, slow.Writer));
        var patient = Channel.CreateUnbounded<IServerMessage>();
        Assert.True(arena.ConnectViewer(streamId, patient.Writer));
        var full = Channel.CreateBounded<IServerMessage>(1);
        Assert.True(full.Writer.TryWrite(new GameSnapshot(streamId, 0, arena.FindStream(streamId)!.Snapshot)));
        Assert.False(arena.ConnectViewer(streamId, full.Writer));

        var result = await battle.WaitAsync(TimeSpan.FromSeconds(30));
        var waitingResult = await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(result.Finished);
        Assert.Equal(result.MatchId, waitingResult.MatchId);
        Assert.True(slow.Reader.TryRead(out _));
        await slow.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        while (patient.Reader.TryRead(out _))
        {
        }

        await patient.Reader.Completion.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Empty(arena.Streams());
        var finalView = arena.FindStream(streamId);
        Assert.NotNull(finalView);
        Assert.Equal("Won", finalView!.Info.Status);
    }

    private static async Task<WebApplication> StartHost(BattleServer server, ArenaService arena)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var host = builder.Build();
        host.UseWebSockets();
        host.MapStreams(server, arena);
        host.MapArena(arena);
        await host.StartAsync();
        return host;
    }

    private static async Task<int> Upload(HttpClient http, string address, string session, string source, CancellationToken token)
    {
        var response = await http.PostAsync(address + "/api/programs",
            new StringContent($$"""{"token":"{{session}}","source":{{JsonSerializer.Serialize(source)}}}""", Encoding.UTF8, "application/json"), token);
        var body = await ReadJson(response);
        return body.GetProperty("versionId").GetInt32();
    }

    private static async Task<JsonElement?> ReadOrNull(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, token);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        using var json = JsonDocument.Parse(message.ToArray());
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> Read(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = new byte[8192];
        using var message = new MemoryStream();
        ValueWebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer.AsMemory(), token);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        using var json = JsonDocument.Parse(message.ToArray());
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
