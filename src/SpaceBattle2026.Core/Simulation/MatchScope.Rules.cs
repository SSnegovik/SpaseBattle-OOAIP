using System.Text.Json;

namespace SpaceBattle2026.Core;

internal sealed partial class MatchScope
{
    private ICommand ReuseOrBuild(IGameItem item, string rule, Func<ICommand> create)
    {
        var byRule = commandCache.GetValue(item, static _ => new Dictionary<string, ICommand>(StringComparer.Ordinal));
        if (!byRule.TryGetValue(rule, out var command))
        {
            command = create();
            byRule.Add(rule, command);
        }

        return command;
    }

    private static MatchScope BuildRootScope()
    {
        var scope = new MatchScope();
        scope.Bind("Ioc.Register", (active, args) =>
            new ActionCommand(() => active.Bind((string)args[0], (Factory)args[1])));

        GeneratedCatalog.Register(scope);

        scope.Register("MacroCommand", (active, args) =>
        {
            var item = (IGameItem)args[0];
            var rule = (string)args[1];
            return active.ReuseOrBuild(item, rule, () =>
            {
                var operations = active.Resolve<string[]>($"{rule}.config");
                return new MacroCommand(item, buffered =>
                    operations.Select(key => active.Resolve<ICommand>(key, buffered)).ToArray());
            });
        });
        scope.Register("Movement", (active, args) => active.Resolve<ICommand>("MacroCommand", args[0], "Movement"));
        scope.Register("StraightMove", (active, args) => active.Resolve<ICommand>("MacroCommand", args[0], "StraightMove"));
        scope.Register("RotateClockwise", (active, args) => active.Resolve<ICommand>("MacroCommand", args[0], "RotateClockwise"));
        scope.Register("RotateCounterClockwise", (active, args) => active.Resolve<ICommand>("MacroCommand", args[0], "RotateCounterClockwise"));
        scope.Register("Fire", (active, args) => active.Resolve<ICommand>("MacroCommand", args[0], "Fire"));
        return scope;
    }

    private static string? ReadRuleJson(CombatSettings config, string ruleName) =>
        config.RuleConfigs is not null && config.RuleConfigs.TryGetValue(ruleName, out var json) ? json : null;

    private static string ReadEmbeddedMovement(bool withFuel)
    {
        var name = withFuel ? "MovementWithFuel" : "Movement";
        using var stream = typeof(MatchScope).Assembly.GetManifestResourceStream($"SpaceBattle2026.Core.Rules.{name}.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string[] ParseRuleOperations(
        string ruleName,
        string json,
        string requiredPrefix,
        string? requiredCommand,
        int? fuelCost,
        int? ammoCost)
    {
        var operations = ReadOperationKeys(ruleName, json);

        var requiredCount = 0;
        var usesFuel = false;
        var usesAmmo = false;
        foreach (var key in operations)
        {
            if (key is null || !key.StartsWith(requiredPrefix, StringComparison.Ordinal) || !HasBinding(key))
                throw new FormatException($"{ruleName} contains unknown operation '{key ?? "null"}'.");

            if (key == requiredCommand)
                requiredCount++;

            usesFuel |= key is "Commands.CheckFuel" or "Commands.BurnFuel";
            usesAmmo |= key == "Commands.ConsumeMissile";
        }

        if (requiredCommand is not null && requiredCount != 1)
            throw new FormatException($"{ruleName} must contain exactly one '{requiredCommand}' operation.");

        if (requiredCommand is null && operations.Length == 0)
            throw new FormatException($"{ruleName} must contain at least one operation.");

        if (fuelCost is null && usesFuel)
            throw new FormatException($"{ruleName} requires a fuel cost when using fuel operations.");

        if (ammoCost is null && usesAmmo)
            throw new FormatException($"{ruleName} requires a missile ammo cost when using ammo operations.");

        return operations;
    }

    private static string[] ReadOperationKeys(string ruleName, string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Null)
                return [];

            if (root.ValueKind != JsonValueKind.Array)
                throw new JsonException("The root value is not an array.");

            var keys = new List<string?>();
            foreach (var element in root.EnumerateArray())
                keys.Add(element.ValueKind == JsonValueKind.String ? element.GetString() : null);

            return keys.Select(key => key!).ToArray();
        }
        catch (JsonException error)
        {
            throw new FormatException($"{ruleName} must be a JSON array of operation keys. {error.Message}", error);
        }
    }
}
