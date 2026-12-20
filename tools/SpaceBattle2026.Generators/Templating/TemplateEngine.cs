namespace SpaceBattle2026.Generators;

/// <summary>
/// Простой шаблонизатор: подставляет значения в именованные места вида {{Name}}
/// в шаблонах из папки Templates (*.txt, встроенные ресурсы).
/// </summary>
internal sealed class TemplateEngine
{
    private const string ResourcePrefix = "SpaceBattle2026.Generators.Templates.";

    private static readonly string[] TemplateNames =
    [
        "AdapterFile",
        "AdapterFactoryInterface",
        "AdapterPropertyReadOnly",
        "AdapterPropertyWritable",
        "AdapterFactoryRegistration",
        "PropertyReadRegistration",
        "PropertyWriteRegistration",
        "StrategyRegistration",
        "CommandRegistration",
        "GeneratedCatalog"
    ];

    private readonly Dictionary<string, string> templates =
        TemplateNames.ToDictionary(static name => name, static name => Load(name), StringComparer.Ordinal);

    public string Render(string templateName, IReadOnlyDictionary<string, string> values)
    {
        var result = templates[templateName];

        foreach (var pair in values)
        {
            result = result.Replace("{{" + pair.Key + "}}", pair.Value, StringComparison.Ordinal);
        }

        return result;
    }

    private static string Load(string name)
    {
        using var stream = typeof(TemplateEngine).Assembly
            .GetManifestResourceStream(ResourcePrefix + name + ".txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
