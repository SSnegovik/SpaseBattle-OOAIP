using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace SpaceBattle2026.Server;

public static class UiEndpoints
{
    private const string TypeHtml = "text/html; charset=utf-8";
    private const string TypeJavaScript = "text/javascript; charset=utf-8";
    private const string TypeCss = "text/css; charset=utf-8";

    public static void MapUi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/", () => Asset("index.html", TypeHtml));
        endpoints.MapGet("/ui", () => Asset("index.html", TypeHtml));
        endpoints.MapGet("/ui/app.js", () => Asset("app.js", TypeJavaScript));
        endpoints.MapGet("/ui/styles.css", () => Asset("styles.css", TypeCss));
    }

    private static IResult Asset(string name, string contentType) =>
        Results.Content(Read(name), contentType);

    private static string Read(string name)
    {
        var assembly = typeof(UiEndpoints).Assembly;
        using var stream = assembly.GetManifestResourceStream("SpaceBattle2026.Server.Ui." + name)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }
}
