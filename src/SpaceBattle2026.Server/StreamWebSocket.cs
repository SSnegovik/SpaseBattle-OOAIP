using System.Net.WebSockets;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SpaceBattle2026.Server;

public static class StreamWebSocket
{
    private const int BufferBytes = 64;

    public static IEndpointConventionBuilder MapStreams(this IEndpointRouteBuilder endpoints, BattleServer server, ArenaService arena)
    {
        endpoints.MapGet("/streams", () => Results.Json(
            server.ListStreams().Where(info => info.Status == "InProgress").Concat(arena.Streams()).ToArray()));
        endpoints.MapGet("/streams/{gameId:int}", (int gameId) => GetStream(gameId, server, arena));
        return endpoints.MapGet("/stream", (HttpContext context) => HandleAsync(context, server, arena));
    }

    private static IResult GetStream(int gameId, BattleServer server, ArenaService arena)
    {
        var view = server.FindStream(gameId) ?? arena.FindStream(gameId);
        return view is null ? Results.NotFound() : Results.Json(view);
    }

    private static async Task HandleAsync(HttpContext context, BattleServer server, ArenaService arena)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        if (!int.TryParse(context.Request.Query["gameId"], out var gameId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            return;
        }

        var isServerGame = server.HasGame(gameId);
        if (!isServerGame && !arena.HasStream(gameId))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var outgoing = Channel.CreateBounded<IServerMessage>(new BoundedChannelOptions(32) { SingleReader = true });
        var connected = isServerGame
            ? await server.ConnectViewer(gameId, outgoing.Writer)
            : arena.ConnectViewer(gameId, outgoing.Writer);
        if (!connected)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        using var socket = await context.WebSockets.AcceptWebSocketAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted);
        try
        {
            var sending = BattleWebSocket.IgnoreDisconnectAsync(() => SendAsync(socket, outgoing.Reader, cancellation.Token));
            var receiving = BattleWebSocket.IgnoreDisconnectAsync(() => ReceiveAsync(socket, cancellation.Token));
            var completed = await Task.WhenAny(sending, receiving);
            outgoing.Writer.TryComplete();
            await BattleWebSocket.IgnoreDisconnectAsync(() =>
                socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted));
            if (completed == sending)
                await Task.WhenAny(receiving, Task.Delay(1000, context.RequestAborted));

            await cancellation.CancelAsync();
            await Task.WhenAll(sending, receiving);
        }
        finally
        {
            if (isServerGame)
                server.DisconnectViewer(gameId, outgoing.Writer);
            else
                arena.DisconnectViewer(gameId, outgoing.Writer);
        }
    }

    private static async Task SendAsync(WebSocket socket, ChannelReader<IServerMessage> output, CancellationToken token)
    {
        await foreach (var message in output.ReadAllAsync(token))
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(message, message.GetType(), BattleWebSocket.Json);
            await socket.SendAsync(bytes.AsMemory(), WebSocketMessageType.Text, true, token);
        }
    }

    private static async Task ReceiveAsync(WebSocket socket, CancellationToken token)
    {
        var buffer = new byte[BufferBytes];
        while (true)
        {
            var result = await socket.ReceiveAsync(buffer.AsMemory(), token);
            if (result.MessageType == WebSocketMessageType.Close)
                return;
        }
    }
}
