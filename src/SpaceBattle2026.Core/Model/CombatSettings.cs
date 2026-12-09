namespace SpaceBattle2026.Core;

public enum HullCollisionMode
{
    Destroy,
    Bounce
}

public sealed record VesselSeed(
    int VesselId,
    int PlayerId,
    IntVector Position,
    double Direction,
    int Fuel,
    int Missiles = 0,
    bool IsTanker = false,
    double? Speed = null);

public sealed record AsteroidSeed(
    IntVector Position,
    double Direction);

public sealed record CombatSettings
{
    public int Width { get; init; } = 10;
    public int Height { get; init; } = 10;
    public double VesselSpeed { get; init; } = 1d;
    public double MissileSpeed { get; init; } = 2d;
    public double AsteroidSpeed { get; init; } = 1d;
    public double RotationStepRadians { get; init; } = Math.PI / 2;
    public int? MovementFuelCost { get; init; }
    public string? MovementJson { get; init; }
    public int? MissileAmmoCost { get; init; } = 1;
    public bool AllowFriendlyFire { get; init; }
    public bool RefuelEnabled { get; init; }
    public int MaxFuelTransfer { get; init; } = 1;
    public int? AsteroidSpawnPeriod { get; init; }
    public IReadOnlyList<AsteroidSeed> AsteroidSeeds { get; init; } = [];
    public HullCollisionMode HullCollisionMode { get; init; } = HullCollisionMode.Destroy;
    public string? HullCollisionRuleKey { get; init; }
    public IReadOnlyDictionary<string, string>? RuleConfigs { get; init; }
    public IReadOnlyDictionary<string, Func<IReadOnlyList<Vessel>, ICommand>>? CollisionStrategies { get; init; }
    public IReadOnlyList<VesselSeed> InitialVessels { get; init; } = [];
}
