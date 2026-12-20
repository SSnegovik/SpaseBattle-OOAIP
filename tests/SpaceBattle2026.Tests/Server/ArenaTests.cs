using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle2026.Server;

namespace SpaceBattle2026.Tests;

public sealed class ArenaTests
{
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
    public async Task ArenaFlowCoversRegistrationProgramBattleRatingAndErrors()
    {
        var arena = new ArenaService();
        await using var host = await StartHost(arena);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using var http = new HttpClient();
        var address = host.Urls.Single();

        var scenarios = await Get(http, address + "/api/scenarios", token.Token);
        Assert.Equal(3, scenarios.GetArrayLength());
        Assert.Contains(scenarios.EnumerateArray(), item => item.GetProperty("id").GetString() == "duel");

        var registered = await Post(http, address + "/api/register", """{"login":"player","password":"secret"}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, registered.StatusCode);
        var registerBody = await ReadJson(registered);
        var sessionToken = registerBody.GetProperty("token").GetString()!;
        Assert.Equal("player", registerBody.GetProperty("player").GetProperty("login").GetString());

        var duplicate = await Post(http, address + "/api/register", """{"login":"player","password":"secret"}""", token.Token);
        Assert.Equal(HttpStatusCode.BadRequest, duplicate.StatusCode);
        var wrongPassword = await Post(http, address + "/api/login", """{"login":"player","password":"nope"}""", token.Token);
        Assert.Equal(HttpStatusCode.BadRequest, wrongPassword.StatusCode);
        var login = await Post(http, address + "/api/login", """{"login":"player","password":"secret"}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        var rejected = await Post(http, address + "/api/programs",
            $$"""{"token":"{{sessionToken}}","source":"not a program"}""", token.Token);
        var rejectedBody = await ReadJson(rejected);
        Assert.Equal("Rejected", rejectedBody.GetProperty("status").GetString());
        var rejectedId = rejectedBody.GetProperty("versionId").GetInt32();

        var uploaded = await Post(http, address + "/api/programs",
            $$"""{"token":"{{sessionToken}}","source":{{JsonSerializer.Serialize(GuardProgram)}}}""", token.Token);
        var revision = await ReadJson(uploaded);
        Assert.Equal("Admitted", revision.GetProperty("status").GetString());
        var versionId = revision.GetProperty("versionId").GetInt32();

        var programs = await Get(http, address + "/api/programs?token=" + sessionToken, token.Token);
        Assert.Equal(2, programs.GetArrayLength());

        var battle = await Post(http, address + "/api/battle",
            $$"""{"token":"{{sessionToken}}","scenarioId":"duel","versionId":{{versionId}}}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, battle.StatusCode);
        var battleBody = await ReadJson(battle);
        Assert.True(battleBody.GetProperty("finished").GetBoolean(), battleBody.GetRawText());
        Assert.Equal("Won", battleBody.GetProperty("result").GetProperty("outcome").GetString());
        Assert.True(battleBody.GetProperty("frames").GetArrayLength() > 1);
        Assert.Equal(2, battleBody.GetProperty("players").GetArrayLength());

        var profile = await Get(http, address + "/api/profile?token=" + sessionToken, token.Token);
        Assert.Equal("player", profile.GetProperty("player").GetProperty("login").GetString());
        Assert.True(profile.GetProperty("player").GetProperty("rating").GetInt32() != 1000);
        Assert.Equal(profile.GetProperty("player").GetProperty("rating").GetInt32(), profile.GetProperty("stats").GetProperty("rating").GetInt32());

        var leaderboard = await Get(http, address + "/api/leaderboard", token.Token);
        Assert.Equal(3, leaderboard.GetArrayLength());
        var history = await Get(http, address + "/api/history", token.Token);
        Assert.Equal(1, history.GetArrayLength());

        Assert.Equal(HttpStatusCode.BadRequest, (await GetRaw(http, address + "/api/profile?token=missing", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/programs",
            """{"token":"missing","source":"x"}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{sessionToken}}","scenarioId":"unknown","versionId":{{versionId}}}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{sessionToken}}","scenarioId":"duel","versionId":{{rejectedId}}}""", token.Token)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(http, address + "/api/battle",
            $$"""{"token":"{{sessionToken}}","scenarioId":"duel","versionId":999}""", token.Token)).StatusCode);
    }

    [Fact]
    public async Task ArenaUsesProposalWhenRatingGapIsLarge()
    {
        var arena = new ArenaService();
        await using var host = await StartHost(arena);
        using var token = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var http = new HttpClient();
        var address = host.Urls.Single();
        var session = await ReadJson(await Post(http, address + "/api/register", """{"login":"challenger","password":"secret"}""", token.Token));
        var sessionToken = session.GetProperty("token").GetString()!;
        var revision = await ReadJson(await Post(http, address + "/api/programs",
            $$"""{"token":"{{sessionToken}}","source":{{JsonSerializer.Serialize(GuardProgram)}}}""", token.Token));
        var versionId = revision.GetProperty("versionId").GetInt32();

        var battle = await Post(http, address + "/api/battle",
            $$"""{"token":"{{sessionToken}}","scenarioId":"arena","versionId":{{versionId}}}""", token.Token);
        Assert.Equal(HttpStatusCode.OK, battle.StatusCode);
        var body = await ReadJson(battle);
        Assert.True(body.GetProperty("matchId").GetInt32() > 0);
        Assert.True(body.GetProperty("frames").GetArrayLength() > 0);
    }

    [Fact]
    public void ArenaReportsUnfinishedBattleWhenTurnLimitIsReached()
    {
        var arena = new ArenaService(maxTurns: 1);
        var session = arena.Register("limited", "secret");
        var revision = arena.Upload(session.Token, GuardProgram);
        var battle = arena.Battle(session.Token, "duel", revision.VersionId);
        Assert.False(battle.Finished);
        Assert.Null(battle.Result);
        Assert.Contains("не завершён", battle.Message);
    }

    [Fact]
    public void ArenaRunsMeteorScenario()
    {
        var arena = new ArenaService(maxTurns: 2);
        var session = arena.Register("meteor", "secret");
        var revision = arena.Upload(session.Token, GuardProgram);
        var battle = arena.Battle(session.Token, "meteors", revision.VersionId);
        Assert.True(battle.MatchId > 0);
        Assert.True(battle.Frames.Count > 1);
    }

    private static async Task<WebApplication> StartHost(ArenaService arena)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var host = builder.Build();
        host.MapArena(arena);
        await host.StartAsync();
        return host;
    }

    private static async Task<HttpResponseMessage> Post(HttpClient http, string url, string json, CancellationToken token) =>
        await http.PostAsync(url, new StringContent(json, Encoding.UTF8, "application/json"), token);

    private static Task<HttpResponseMessage> GetRaw(HttpClient http, string url, CancellationToken token) =>
        http.GetAsync(url, token);

    private static async Task<JsonElement> Get(HttpClient http, string url, CancellationToken token)
    {
        var response = await http.GetAsync(url, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJson(response);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response)
    {
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return document.RootElement.Clone();
    }
}
