using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;
using SpaceBattle2026.Server;

namespace SpaceBattle2026.Tests;

public sealed class UiTests
{
    [Fact]
    public async Task UiServesPageAndAssetsWithoutAgentToken()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var host = builder.Build();
        host.MapUi();
        await host.StartAsync();

        using var token = new CancellationTokenSource(ServerQueueTests.Timeout);
        using var http = new HttpClient();
        var address = host.Urls.Single();

        using var page = await http.GetAsync(address + "/", token.Token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
        var html = await page.Content.ReadAsStringAsync(token.Token);
        Assert.Contains("SpaceBattle2026", html);
        Assert.Contains("/ui/app.js", html);
        Assert.Contains("/ui/styles.css", html);

        using var alias = await http.GetAsync(address + "/ui", token.Token);
        Assert.Equal(HttpStatusCode.OK, alias.StatusCode);
        Assert.Equal(html, await alias.Content.ReadAsStringAsync(token.Token));

        using var script = await http.GetAsync(address + "/ui/app.js", token.Token);
        Assert.Equal(HttpStatusCode.OK, script.StatusCode);
        Assert.Equal("text/javascript", script.Content.Headers.ContentType?.MediaType);
        var js = await script.Content.ReadAsStringAsync(token.Token);
        Assert.Contains("/streams", js);
        Assert.Contains("/stream?gameId=", js);
        Assert.Contains("battleSnapshot", js);

        using var styles = await http.GetAsync(address + "/ui/styles.css", token.Token);
        Assert.Equal(HttpStatusCode.OK, styles.StatusCode);
        Assert.Equal("text/css", styles.Content.Headers.ContentType?.MediaType);
        Assert.Contains("--p1", await styles.Content.ReadAsStringAsync(token.Token));
    }
}
