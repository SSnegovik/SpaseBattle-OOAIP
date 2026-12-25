using System.Runtime.CompilerServices;
using System.Text.Json;

namespace SpaceBattle2026.Core;

internal sealed partial class MatchScope
{
    internal delegate object Factory(MatchScope scope, object[] args);

    private static readonly MatchScope rootScope = BuildRootScope();
    private readonly List<Binding> bindings = [];
    private readonly ConditionalWeakTable<IGameItem, Dictionary<string, ICommand>> commandCache = new();
    private readonly MatchScope? fallback;

    private readonly record struct Binding(string Key, Factory Factory);

    private MatchScope()
    {
    }

    public MatchScope(Arena field, int? movementFuelCost, string? movementJson = null)
        : this(new CombatSettings { MovementFuelCost = movementFuelCost, MovementJson = movementJson }, field)
    {
    }

    public MatchScope(CombatSettings config, Arena field)
    {
        fallback = rootScope;
        var fuelCost = config.MovementFuelCost.GetValueOrDefault();
        ArgumentOutOfRangeException.ThrowIfNegative(fuelCost, "movementFuelCost");

        Bind("Arena", (_, _) => field);
        Bind("MovementFuelCost", (_, _) => new MovementFuelCost(fuelCost));
        Bind("MissileAmmoCost", (_, _) => new MissileAmmoCost(config.MissileAmmoCost.GetValueOrDefault()));
        Bind("FuelTransferLimit", (_, _) => new FuelTransferLimit(config.MaxFuelTransfer));
        Bind("RotationSettings", (_, _) => RotationSettings.FromStep(config.RotationStepRadians));
        Bind("IMovingObject.Position.Set", (_, args) => new ActionCommand(() =>
        {
            var destination = (IntVector)args[1];
            if (!field.Contains(destination.X, destination.Y))
                throw new OutsideBattlefieldException();

            ((IGameItem)args[0]).SetValue(nameof(IMovingObject.Position), destination);
        }));

        var movementJson = config.MovementJson
            ?? ReadRuleJson(config, "Movement")
            ?? ReadEmbeddedMovement(config.MovementFuelCost.HasValue);
        var fireJson = ReadRuleJson(config, "Fire")
            ?? (config.MissileAmmoCost.HasValue
                ? """["Commands.ConsumeMissile", "Commands.LaunchMissile"]"""
                : """["Commands.LaunchMissile"]""");
        var rotateCwJson = ReadRuleJson(config, "RotateClockwise") ?? """["Commands.RotateClockwise"]""";
        var rotateCcwJson = ReadRuleJson(config, "RotateCounterClockwise") ?? """["Commands.RotateCounterClockwise"]""";
        var straightMoveJson = ReadRuleJson(config, "StraightMove") ?? """["Commands.Move"]""";

        var movementOperations = ParseRuleOperations("Movement", movementJson, "Commands.", "Commands.Move", config.MovementFuelCost, config.MissileAmmoCost);
        var fireOperations = ParseRuleOperations("Fire", fireJson, "Commands.", "Commands.LaunchMissile", config.MovementFuelCost, config.MissileAmmoCost);
        var rotateCwOperations = ParseRuleOperations("RotateClockwise", rotateCwJson, "Commands.", "Commands.RotateClockwise", config.MovementFuelCost, config.MissileAmmoCost);
        var rotateCcwOperations = ParseRuleOperations("RotateCounterClockwise", rotateCcwJson, "Commands.", "Commands.RotateCounterClockwise", config.MovementFuelCost, config.MissileAmmoCost);
        var straightMoveOperations = ParseRuleOperations("StraightMove", straightMoveJson, "Commands.", "Commands.Move", config.MovementFuelCost, config.MissileAmmoCost);

        Bind("Movement.config", (_, _) => movementOperations);
        Bind("Fire.config", (_, _) => fireOperations);
        Bind("RotateClockwise.config", (_, _) => rotateCwOperations);
        Bind("RotateCounterClockwise.config", (_, _) => rotateCcwOperations);
        Bind("StraightMove.config", (_, _) => straightMoveOperations);
    }

    public T Resolve<T>(string key, params object[] args) => (T)LookupFactory(key)(this, args);

    internal void Register(string key, Factory factory) =>
        Resolve<ICommand>("Ioc.Register", key, factory).Execute();

    internal void Bind(string key, Factory factory)
    {
        for (var index = bindings.Count - 1; index >= 0; index--)
        {
            if (!string.Equals(bindings[index].Key, key, StringComparison.Ordinal))
                continue;

            bindings[index] = new Binding(key, factory);
            return;
        }

        bindings.Add(new Binding(key, factory));
    }

    internal void ConfigureCollisionRule(CombatSettings config)
    {
        var defaultKey = config.HullCollisionRuleKey
            ?? (config.HullCollisionMode == HullCollisionMode.Bounce
                ? "Collisions.Vessel.Bounce"
                : "Collisions.Vessel.Destroy");
        var collisionJson = ReadRuleJson(config, "Collisions.Vessel")
            ?? JsonSerializer.Serialize(new[] { defaultKey });
        var operations = ParseRuleOperations("Collisions.Vessel", collisionJson, "Collisions.Vessel.", null, config.MovementFuelCost, config.MissileAmmoCost);
        Bind("Collisions.Vessel.config", (_, _) => operations);
        Bind("Collisions.Vessel", (active, args) => new ActionCommand(() =>
        {
            foreach (var key in active.Resolve<string[]>("Collisions.Vessel.config"))
                active.Resolve<ICommand>(key, args).Execute();
        }));
    }

    private Factory? FindLocal(string key)
    {
        for (var index = bindings.Count - 1; index >= 0; index--)
        {
            if (string.Equals(bindings[index].Key, key, StringComparison.Ordinal))
                return bindings[index].Factory;
        }

        return null;
    }

    private bool HasBinding(string key) =>
        FindLocal(key) is not null || (fallback?.HasBinding(key) ?? false);

    private Factory LookupFactory(string key) =>
        FindLocal(key)
        ?? fallback?.LookupFactory(key)
        ?? throw new KeyNotFoundException($"IoC key '{key}' is not registered.");
}
