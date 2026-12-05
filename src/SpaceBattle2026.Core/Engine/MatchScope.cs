using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SpaceBattle2026.Core;

internal sealed class MatchScope
{
    internal delegate object Factory(MatchScope scope, object[] args);

    private static readonly MatchScope shared = CreateShared();
    private readonly Dictionary<string, Factory> factories = new(StringComparer.Ordinal);
    private readonly ConditionalWeakTable<IGameItem, Dictionary<string, ICommand>> ruleCommands = new();
    private readonly MatchScope? parent;

    private MatchScope()
    {
    }

    public MatchScope(Arena field, int? movementFuelCost, string? movementJson = null)
        : this(new CombatSettings { MovementFuelCost = movementFuelCost, MovementJson = movementJson }, field)
    {
    }

    public MatchScope(CombatSettings config, Arena field)
    {
        parent = shared;
        var fuelCost = config.MovementFuelCost.GetValueOrDefault();
        ArgumentOutOfRangeException.ThrowIfNegative(fuelCost, "movementFuelCost");

        Register("Arena", (_, _) => field);
        Register("MovementFuelCost", (_, _) => new MovementFuelCost(fuelCost));
        Register("MissileAmmoCost", (_, _) => new MissileAmmoCost(config.MissileAmmoCost.GetValueOrDefault()));
        Register("FuelTransferLimit", (_, _) => new FuelTransferLimit(config.MaxFuelTransfer));
        Register("RotationSettings", (_, _) => RotationSettings.FromStep(config.RotationStepRadians));
        Register("IMovingObject.Position.Set", (_, args) => new ActionCommand(() =>
        {
            var destination = (IntVector)args[1];
            if (!field.Contains(destination.X, destination.Y))
                throw new OutsideBattlefieldException();

            ((IGameItem)args[0]).SetValue(nameof(IMovingObject.Position), destination);
        }));

        var movementJson = config.MovementJson
            ?? GetRuleJson(config, "Movement")
            ?? ReadDefaultMovement(config.MovementFuelCost.HasValue);
        var fireJson = GetRuleJson(config, "Fire")
            ?? (config.MissileAmmoCost.HasValue
                ? """["Commands.ConsumeMissile", "Commands.LaunchMissile"]"""
                : """["Commands.LaunchMissile"]""");
        var rotateCwJson = GetRuleJson(config, "RotateClockwise") ?? """["Commands.RotateClockwise"]""";
        var rotateCcwJson = GetRuleJson(config, "RotateCounterClockwise") ?? """["Commands.RotateCounterClockwise"]""";
        var straightMoveJson = GetRuleJson(config, "StraightMove") ?? """["Commands.Move"]""";

        var movementOperations = LoadRuleOperations("Movement", movementJson, "Commands.", "Commands.Move", config.MovementFuelCost, config.MissileAmmoCost);
        var fireOperations = LoadRuleOperations("Fire", fireJson, "Commands.", "Commands.LaunchMissile", config.MovementFuelCost, config.MissileAmmoCost);
        var rotateCwOperations = LoadRuleOperations("RotateClockwise", rotateCwJson, "Commands.", "Commands.RotateClockwise", config.MovementFuelCost, config.MissileAmmoCost);
        var rotateCcwOperations = LoadRuleOperations("RotateCounterClockwise", rotateCcwJson, "Commands.", "Commands.RotateCounterClockwise", config.MovementFuelCost, config.MissileAmmoCost);
        var straightMoveOperations = LoadRuleOperations("StraightMove", straightMoveJson, "Commands.", "Commands.Move", config.MovementFuelCost, config.MissileAmmoCost);

        Register("Movement.config", (_, _) => movementOperations);
        Register("Fire.config", (_, _) => fireOperations);
        Register("RotateClockwise.config", (_, _) => rotateCwOperations);
        Register("RotateCounterClockwise.config", (_, _) => rotateCcwOperations);
        Register("StraightMove.config", (_, _) => straightMoveOperations);
    }

    public T Resolve<T>(string key, params object[] args) => (T)FindFactory(key)(this, args);

    internal void Register(string key, Factory factory) =>
        Resolve<ICommand>("Ioc.Register", key, factory).Execute();

    internal void LoadCollisionRule(CombatSettings config)
    {
        var defaultKey = config.HullCollisionRuleKey
            ?? (config.HullCollisionMode == HullCollisionMode.Bounce
                ? "Collisions.Vessel.Bounce"
                : "Collisions.Vessel.Destroy");
        var collisionJson = GetRuleJson(config, "Collisions.Vessel")
            ?? JsonSerializer.Serialize(new[] { defaultKey });
        var operations = LoadRuleOperations("Collisions.Vessel", collisionJson, "Collisions.Vessel.", null, config.MovementFuelCost, config.MissileAmmoCost);
        Register("Collisions.Vessel.config", (_, _) => operations);
        Register("Collisions.Vessel", (active, args) => new ActionCommand(() =>
        {
            foreach (var key in active.Resolve<string[]>("Collisions.Vessel.config"))
                active.Resolve<ICommand>(key, args).Execute();
        }));
    }

    private bool IsRegistered(string key) =>
        factories.ContainsKey(key) || (parent?.IsRegistered(key) ?? false);

    private Factory FindFactory(string key)
    {
        if (factories.TryGetValue(key, out var factory))
            return factory;

        return parent?.FindFactory(key) ?? throw new KeyNotFoundException($"IoC key '{key}' is not registered.");
    }

    private ICommand GetOrCreateCommand(IGameItem item, string rule, Func<ICommand> create)
    {
        var byRule = ruleCommands.GetValue(item, static _ => new Dictionary<string, ICommand>(StringComparer.Ordinal));
        if (!byRule.TryGetValue(rule, out var command))
        {
            command = create();
            byRule.Add(rule, command);
        }

        return command;
    }

    private static MatchScope CreateShared()
    {
        var scope = new MatchScope();
        scope.factories["Ioc.Register"] = (active, args) =>
            new ActionCommand(() => active.factories[(string)args[0]] = (Factory)args[1]);

        GeneratedCatalog.Register(scope);

        scope.Register("MacroCommand", (active, args) =>
        {
            var item = (IGameItem)args[0];
            var rule = (string)args[1];
            return active.GetOrCreateCommand(item, rule, () =>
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

    private static string? GetRuleJson(CombatSettings config, string ruleName) =>
        config.RuleConfigs is not null && config.RuleConfigs.TryGetValue(ruleName, out var json) ? json : null;

    private static string ReadDefaultMovement(bool withFuel)
    {
        var name = withFuel ? "MovementWithFuel" : "Movement";
        using var stream = typeof(MatchScope).Assembly.GetManifestResourceStream($"SpaceBattle2026.Core.Rules.{name}.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private string[] LoadRuleOperations(
        string ruleName,
        string json,
        string requiredPrefix,
        string? requiredCommand,
        int? fuelCost,
        int? ammoCost)
    {
        string[] operations;
        try
        {
            operations = JsonSerializer.Deserialize<string[]>(json) ?? [];
        }
        catch (JsonException error)
        {
            throw new FormatException($"{ruleName} must be a JSON array of operation keys. {error.Message}", error);
        }

        foreach (var key in operations)
        {
            if (key is null || !key.StartsWith(requiredPrefix, StringComparison.Ordinal) || !IsRegistered(key))
                throw new FormatException($"{ruleName} contains unknown operation '{key ?? "null"}'.");
        }

        if (requiredCommand is not null)
        {
            if (operations.Count(key => key == requiredCommand) != 1)
                throw new FormatException($"{ruleName} must contain exactly one '{requiredCommand}' operation.");
        }
        else if (operations.Length == 0)
        {
            throw new FormatException($"{ruleName} must contain at least one operation.");
        }

        if (fuelCost is null && operations.Any(key => key is "Commands.CheckFuel" or "Commands.BurnFuel"))
            throw new FormatException($"{ruleName} requires a fuel cost when using fuel operations.");

        if (ammoCost is null && operations.Any(key => key == "Commands.ConsumeMissile"))
            throw new FormatException($"{ruleName} requires a missile ammo cost when using ammo operations.");

        return operations;
    }
}
