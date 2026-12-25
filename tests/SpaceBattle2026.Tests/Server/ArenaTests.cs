using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle2026.Core;
using SpaceBattle2026.Server;

namespace SpaceBattle2026.Tests;

[Collection("Arena")]
public sealed class ArenaTests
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
    public async Task MatchmakingWaitsForSecondPlayerAndRunsBattleForBoth()
    {
        var arena = new ArenaService(startDelayMilliseconds: 0, turnDelayMilliseconds: 0);
        using var server = new BattleServer();
        await using var host = await StartHost(server, arena);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var http = new HttpClient();
        var address = host.Urls.Single();

        var first = await Register(http, address, "first", "secret", token.Token);
        var second = await Register(http, address, "second", "secret", token.Token);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/register", """{"login":"first","password":"secret"}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/login", """{"login":"first","password":"bad"}""", token.Token)).StatusCode);
        var login = await Post(http, address + "/api/login", """{"login":"first","password":"secret"}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var firstVersion = await Upload(http, address, first, HunterProgram, token.Token);
        var secondVersion = await Upload(http, address, second, GuardProgram, token.Token);
        var rejected = await ReadJson(await Post(http, address + "/api/programs",
            $$"""{"token":"{{first}}","source":"not a program"}""", token.Token));
        Assert.Equal("Rejected", rejected.GetProperty("status").GetString());
        var rejectedId = rejected.GetProperty("versionId").GetInt32();

        var scenarios = await Get(http, address + "/api/scenarios", token.Token);
        Assert.Equal(3, scenarios.GetArrayLength());
        var programs = await Get(http, address + "/api/programs?token=" + first, token.Token);
        Assert.Equal(2, programs.GetArrayLength());

        var firstBattle = PostRaw(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"duel","versionId":{{firstVersion}}}""", token.Token);
        await Task.Delay(300, token.Token);
        Assert.False(firstBattle.IsCompleted);
        var beforeSecond = await Get(http, address + "/streams", token.Token);
        Assert.DoesNotContain(beforeSecond.EnumerateArray(), item => item.GetProperty("gameId").GetInt32() >= 1000);

        var secondBattle = PostRaw(http, address + "/api/battle",
            $$"""{"token":"{{second}}","scenarioId":"duel","versionId":{{secondVersion}}}""", token.Token);
        var firstBody = await ReadJson(await firstBattle.WaitAsync(token.Token));
        var secondBody = await ReadJson(await secondBattle.WaitAsync(token.Token));
        Assert.True(firstBody.GetProperty("finished").GetBoolean());
        Assert.Equal(firstBody.GetProperty("matchId").GetInt32(), secondBody.GetProperty("matchId").GetInt32());
        Assert.Equal("Won", firstBody.GetProperty("result").GetProperty("outcome").GetString());

        var profile = await Get(http, address + "/api/profile?token=" + first, token.Token);
        Assert.Equal("first", profile.GetProperty("player").GetProperty("login").GetString());
        Assert.NotEqual(1000, profile.GetProperty("player").GetProperty("rating").GetInt32());
        Assert.Equal(2, (await Get(http, address + "/api/leaderboard", token.Token)).GetArrayLength());
        Assert.Equal(1, (await Get(http, address + "/api/history", token.Token)).GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await GetRaw(http, address + "/api/profile?token=missing", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/programs", """{"token":"missing","source":"x"}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"unknown","versionId":{{firstVersion}}}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"duel","versionId":{{rejectedId}}}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"duel","versionId":999}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle/cancel", """{"token":"missing"}""", token.Token)).StatusCode);
    }

    [Fact]
    public async Task ArenaUsesProposalForLargeRatingGapAndSupportsCancellingSearch()
    {
        var arena = new ArenaService(startDelayMilliseconds: 0, turnDelayMilliseconds: 0);
        using var server = new BattleServer();
        await using var host = await StartHost(server, arena);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var http = new HttpClient();
        var address = host.Urls.Single();
        var first = await Register(http, address, "pro-one", "secret", token.Token);
        var second = await Register(http, address, "pro-two", "secret", token.Token);
        var firstVersion = await Upload(http, address, first, HunterProgram, token.Token);
        var secondVersion = await Upload(http, address, second, GuardProgram, token.Token);

        var proposalFirst = PostRaw(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"arena","versionId":{{firstVersion}}}""", token.Token);
        await Task.Delay(200, token.Token);
        var proposalSecond = PostRaw(http, address + "/api/battle",
            $$"""{"token":"{{second}}","scenarioId":"arena","versionId":{{secondVersion}}}""", token.Token);
        await ReadJson(await proposalFirst.WaitAsync(token.Token));
        await ReadJson(await proposalSecond.WaitAsync(token.Token));

        var waitingBattle = PostRaw(http, address + "/api/battle",
            $$"""{"token":"{{first}}","scenarioId":"duel","versionId":{{firstVersion}}}""", token.Token);
        await Task.Delay(200, token.Token);
        var cancelled = await Post(http, address + "/api/battle/cancel", $$"""{"token":"{{first}}"}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await waitingBattle.WaitAsync(token.Token)).StatusCode);
        await ReadJson(await Post(http, address + "/api/battle/cancel", $$"""{"token":"{{second}}"}""", token.Token));
    }

    [Fact]
    public async Task ArenaDirectRegistryValidatesSessionsScenariosAndSeeds()
    {
        var arena = new ArenaService(maxTurns: 1, startDelayMilliseconds: 0, turnDelayMilliseconds: 0);
        await Assert.ThrowsAsync<ArenaException>(() => arena.BattleAsync("missing", "duel", 1));
        var session = arena.Register("direct", "secret");
        await Assert.ThrowsAsync<ArenaException>(() => arena.BattleAsync(session.Token, "unknown", 1));
        Assert.Throws<ArenaException>(() => arena.CancelSearch("missing"));
        var revision = arena.Upload(session.Token, GuardProgram);
        await Assert.ThrowsAsync<InvalidOperationException>(() => arena.BattleAsync(session.Token, "meteors", 999));

        var other = arena.Register("direct-two", "secret");
        var otherRevision = arena.Upload(other.Token, GuardProgram);
        var waiting = arena.BattleAsync(session.Token, "meteors", revision.VersionId);
        arena.CancelSearch(other.Token);
        arena.CancelSearch(session.Token);
        await Assert.ThrowsAsync<ArenaException>(() => waiting);
        arena.CancelSearch(session.Token);
        arena.CancelSearch(other.Token);

        var again = arena.BattleAsync(session.Token, "meteors", revision.VersionId);
        var partner = arena.BattleAsync(other.Token, "meteors", otherRevision.VersionId);
        var firstResult = await again;
        var secondResult = await partner;
        Assert.Equal(firstResult.MatchId, secondResult.MatchId);
        Assert.False(firstResult.Finished);
        Assert.Single(arena.Streams());
    }

    [Fact]
    public async Task ArenaUsesProposalAfterRatingGap()
    {
        var arena = new ArenaService(startDelayMilliseconds: 0, turnDelayMilliseconds: 0);
        var first = arena.Register("gap-one", "secret");
        var second = arena.Register("gap-two", "secret");
        var firstRevision = arena.Upload(first.Token, HunterProgram);
        var secondRevision = arena.Upload(second.Token, GuardProgram);
        for (var round = 0; round < 10; round++)
        {
            var duelFirst = arena.BattleAsync(first.Token, "duel", firstRevision.VersionId);
            var duelSecond = arena.BattleAsync(second.Token, "duel", secondRevision.VersionId);
            var duelResults = await Task.WhenAll(duelFirst, duelSecond);
            Assert.True(duelResults[0].Finished);
        }

        var firstBattle = arena.BattleAsync(first.Token, "arena", firstRevision.VersionId);
        var secondBattle = arena.BattleAsync(second.Token, "arena", secondRevision.VersionId);
        var results = await Task.WhenAll(firstBattle, secondBattle);
        Assert.Equal(results[0].MatchId, results[1].MatchId);
        Assert.True(results[0].Result is not null);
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

    private static async Task<string> Register(HttpClient http, string address, string login, string password, CancellationToken token)
    {
        var body = await ReadJson(await Post(http, address + "/api/register",
            $$"""{"login":"{{login}}","password":"{{password}}"}""", token));
        return body.GetProperty("token").GetString()!;
    }

    private static async Task<int> Upload(HttpClient http, string address, string session, string source, CancellationToken token)
    {
        var body = await ReadJson(await Post(http, address + "/api/programs",
            $$"""{"token":"{{session}}","source":{{JsonSerializer.Serialize(source)}}}""", token));
        Assert.Equal("Admitted", body.GetProperty("status").GetString());
        return body.GetProperty("versionId").GetInt32();
    }

    private static Task<HttpResponseMessage> Post(HttpClient http, string url, string json, CancellationToken token) =>
        http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static Task<HttpResponseMessage> PostRaw(HttpClient http, string url, string json, CancellationToken token) =>
        http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static Task<HttpResponseMessage> GetRaw(HttpClient http, string url, CancellationToken token) => http.GetAsync(url, token);

    private static async Task<JsonElement> Get(HttpClient http, string url, CancellationToken token)
    {
        var response = await http.GetAsync(url, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
