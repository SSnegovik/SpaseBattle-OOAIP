using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SpaceBattle2026.Server;

public static class ArenaEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    public static void MapArena(this IEndpointRouteBuilder endpoints, ArenaService arena)
    {
        endpoints.MapGet("/api/scenarios", () => Results.Json(arena.Scenarios()));
        endpoints.MapGet("/api/leaderboard", () => Results.Json(arena.Leaderboard()));
        endpoints.MapGet("/api/history", () => Results.Json(arena.History()));
        endpoints.MapPost("/api/register", (RegisterRequest request) => Handle(() => arena.Register(request.Login, request.Password)));
        endpoints.MapPost("/api/login", (LoginRequest request) => Handle(() => arena.Login(request.Login, request.Password)));
        endpoints.MapGet("/api/profile", (string token) => Handle(() => arena.Profile(token)));
        endpoints.MapGet("/api/programs", (string token) => Handle(() => arena.Programs(token)));
        endpoints.MapPost("/api/programs", (ProgramRequest request) => Handle(() => arena.Upload(request.Token, request.Source)));
        endpoints.MapPost("/api/battle/cancel", (CancelRequest request) => Handle(() =>
        {
            arena.CancelSearch(request.Token);
            return new { cancelled = true };
        }));
        endpoints.MapPost("/api/battle", async (BattleRequest request) =>
        {
            try
            {
                return Results.Json(await arena.BattleAsync(request.Token, request.ScenarioId, request.VersionId), Json);
            }
            catch (Exception error)
            {
                return Results.BadRequest(new ArenaError(error.Message));
            }
        });
    }

    private static IResult Handle(Func<object> action)
    {
        try
        {
            return Results.Json(action(), Json);
        }
        catch (Exception error)
        {
            return Results.BadRequest(new ArenaError(error.Message));
        }
    }
}
