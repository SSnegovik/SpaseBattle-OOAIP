using SpaceBattle2026.Generators;

namespace SpaceBattle2026.Tests;

public class TemplateEngineTests
{
    [Fact]
    public void RendersPlaceholdersFromEmbeddedTxtTemplates()
    {
        var engine = new TemplateEngine();

        var rendered = engine.Render("AdapterPropertyWritable", new Dictionary<string, string>
        {
            ["Type"] = "int",
            ["PropertyName"] = "Power",
            ["Key"] = "IProbe.Power"
        });

        Assert.Contains("public int Power", rendered);
        Assert.Contains("get => scope.Resolve<int>(\"IProbe.Power\", item);", rendered);
        Assert.Contains(
            "set => scope.Resolve<global::SpaceBattle2026.Core.ICommand>(\"IProbe.Power.Set\", item, value).Execute();",
            rendered);
    }

    [Fact]
    public void LeavesUnknownPlaceholdersUntouched()
    {
        var engine = new TemplateEngine();

        var rendered = engine.Render("AdapterPropertyReadOnly", new Dictionary<string, string>
        {
            ["Type"] = "int"
        });

        Assert.Contains("{{PropertyName}}", rendered);
        Assert.Contains("{{Key}}", rendered);
    }
}
