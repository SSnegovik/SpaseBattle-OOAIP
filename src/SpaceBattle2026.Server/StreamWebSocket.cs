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

    public static IEndpointConventionBuilder MapStreams(this IEndpointRouteBuilder endpoints, BattleServer server)
    {
        endpoints.MapGet("/streams", () => Results.Json(server.ListStreams()));
        endpoints.MapGet("/streams/{gameId:int}", (int gameId) => GetStream(gameId, server));
        return endpoints.MapGet("/stream", (HttpContext context) => HandleAsync(context, server));
    }

    private static IResult GetStream(int gameId, BattleServer server)
    {
        var view = server.FindStream(gameId);
        return view is null ? Results.NotFound() : Results.Json(view);
    }

    private static async Task HandleAsync(HttpContext context, BattleServer server)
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

        if (!server.HasGame(gameId))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }

        var outgoing = Channel.CreateBounded<IServerMessage>(new BoundedChannelOptions(32) { SingleReader = true });
        if (!await server.ConnectViewer(gameId, outgoing.Writer))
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
            await Task.WhenAny(sending, receiving);
            outgoing.Writer.TryComplete();
            await cancellation.CancelAsync();
            await Task.WhenAll(sending, receiving);
            await BattleWebSocket.IgnoreDisconnectAsync(() =>
                socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, context.RequestAborted));
        }
        finally
        {
            server.DisconnectViewer(gameId, outgoing.Writer);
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
