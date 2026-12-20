using SpaceBattle2026.Core;

namespace SpaceBattle2026.Server;

public sealed record ArenaScenario(string Id, string Name, string Description);

public sealed record ArenaSession(string Token, PlayerProfile Player);

public sealed record ArenaProfile(PlayerProfile Player, RankingRow Stats);

public sealed record ArenaBattleFrame(int Step, CombatSnapshot Snapshot);

public sealed record ArenaBattle(
    int MatchId,
    bool Finished,
    MatchResult? Result,
    IReadOnlyList<ArenaBattleFrame> Frames,
    IReadOnlyList<PlayerProfile> Players,
    string Message);

public sealed record ArenaError(string Message);

public sealed record RegisterRequest(string Login, string Password);

public sealed record LoginRequest(string Login, string Password);

public sealed record ProgramRequest(string Token, string Source);

public sealed record BattleRequest(string Token, string ScenarioId, int VersionId);

public sealed class ArenaException(string message) : Exception(message);

public sealed class ArenaService
{
    public const int DefaultMaxTurns = 60;
    private const string Language = RoslynProgramRunner.DefaultLanguage;

    private const string AttackBot = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class AttackBot : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels
                    .Where(v => v.PlayerId == playerId && v.IsActive)
                    .OrderBy(v => v.VesselId)
                    .First();
                var target = snapshot.Vessels
                    .Where(v => v.PlayerId != playerId && v.IsActive)
                    .OrderBy(v => System.Math.Abs(v.Position.X - ship.Position.X) + System.Math.Abs(v.Position.Y - ship.Position.Y))
                    .FirstOrDefault();
                if (target is null)
                    return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                var dx = target.Position.X - ship.Position.X;
                var dy = target.Position.Y - ship.Position.Y;
                var horizontal = ship.Velocity.X != 0;
                var along = horizontal ? dx : dy;
                var across = horizontal ? dy : dx;
                var speed = horizontal ? ship.Velocity.X : ship.Velocity.Y;
                var toward = along != 0 && System.Math.Sign(along) == System.Math.Sign(speed);
                if (!toward)
                    return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                if (across == 0 && ship.Missiles > 0)
                    return [CombatOrder.Fire(playerId, ship.VesselId)];
                return [CombatOrder.Move(playerId, ship.VesselId)];
            }
        }
        """;

    private const string GuardBot = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class GuardBot : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.Where(v => v.PlayerId == playerId && v.IsActive).OrderBy(v => v.VesselId).First();
                return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
            }
        }
        """;

    private readonly GameServer server = new();
    private readonly int maxTurns;
    private readonly object gate = new();
    private readonly Dictionary<string, LoginSession> sessions = new();
    private readonly (ArenaScenario Info, RuleSet Rules)[] scenarios;
    private readonly (LoginSession Session, int VersionId)[] bots;
    private int botCursor;

    public ArenaService(int maxTurns = DefaultMaxTurns)
    {
        this.maxTurns = maxTurns;
        scenarios =
        [
            (new ArenaScenario("duel", "Дуэль", "Стандартное поле 16×16, два корабля напротив друг друга, три хода топлива и два выстрела. Побеждает первый точный выстрел."),
                new RuleSet("duel", "Дуэль", (first, second) => new CombatSettings
                {
                    Width = 16,
                    Height = 16,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MovementFuelCost = 1,
                    MissileAmmoCost = 1,
                    InitialVessels =
                    [
                        new VesselSeed(10, first, new(2, 2), 0d, Fuel: 20, Missiles: 2),
                        new VesselSeed(20, second, new(14, 13), Math.PI, Fuel: 20, Missiles: 1)
                    ]
                })),
            (new ArenaScenario("meteors", "Метеоритный пояс", "Стандартное поле 16×16 с летящими метеоритами: уклоняйтесь, стреляйте и не стойте на пути камней."),
                new RuleSet("meteors", "Метеоритный пояс", (first, second) => new CombatSettings
                {
                    Width = 16,
                    Height = 16,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MovementFuelCost = 1,
                    MissileAmmoCost = 1,
                    AsteroidSpawnPeriod = 3,
                    AsteroidSeeds = [new(new(8, 0), Math.PI / 2), new(new(3, 15), -Math.PI / 2)],
                    InitialVessels =
                    [
                        new VesselSeed(10, first, new(2, 2), 0d, Fuel: 20, Missiles: 3),
                        new VesselSeed(20, second, new(14, 13), Math.PI, Fuel: 20, Missiles: 3)
                    ]
                })),
            (new ArenaScenario("arena", "Арена с форой", "Открытая арена 16×16. Рейтинг соперника выше, поэтому бой назначается только после согласия обеих сторон."),
                new RuleSet("arena", "Арена с форой", (first, second) => new CombatSettings
                {
                    Width = 16,
                    Height = 16,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MovementFuelCost = 1,
                    MissileAmmoCost = 1,
                    InitialVessels =
                    [
                        new VesselSeed(10, first, new(2, 2), 0d, Fuel: 20, Missiles: 2),
                        new VesselSeed(20, second, new(14, 13), Math.PI, Fuel: 20, Missiles: 1)
                    ]
                }, AllowDeclineOnRatingGap: true, MaxRatingGapRatio: 0.2))
        ];
        foreach (var (_, rules) in scenarios)
            server.RegisterRuleSet(rules);

        var ids = scenarios.Select(item => item.Info.Id).ToArray();
        bots =
        [
            CreateBot("bot-alpha", AttackBot, ids),
            CreateBot("bot-beta", GuardBot, ids)
        ];
    }

    public ArenaScenario[] Scenarios() => scenarios.Select(item => item.Info).ToArray();

    public ArenaSession Register(string login, string password)
    {
        lock (gate)
        {
            var player = server.RegisterPlayer(login, password);
            return Attach(server.Login(login, password), player);
        }
    }

    public ArenaSession Login(string login, string password)
    {
        lock (gate)
        {
            var session = server.Login(login, password);
            return Attach(session, server.GetPlayer(session.PlayerId));
        }
    }

    public ArenaProfile Profile(string token)
    {
        lock (gate)
        {
            var session = RequireSession(token);
            var player = server.GetPlayer(session.PlayerId);
            var stats = server.GetLeaderboard().Single(row => row.PlayerId == session.PlayerId);
            return new ArenaProfile(player, stats);
        }
    }

    public IReadOnlyList<ProgramRevision> Programs(string token)
    {
        lock (gate)
            return server.GetPlayerPrograms(RequireSession(token).PlayerId);
    }

    public ProgramRevision Upload(string token, string source)
    {
        lock (gate)
            return server.UploadProgram(RequireSession(token), Language, source);
    }

    public IReadOnlyList<RankingRow> Leaderboard()
    {
        lock (gate)
            return server.GetLeaderboard();
    }

    public IReadOnlyList<MatchResult> History()
    {
        lock (gate)
            return server.GetMatchHistory();
    }

    public ArenaBattle Battle(string token, string scenarioId, int versionId)
    {
        lock (gate)
        {
            var session = RequireSession(token);
            if (!scenarios.Any(item => item.Info.Id == scenarioId))
                throw new ArenaException("Сценарий не найден.");

            server.SelectRules(session, [scenarioId]);
            server.ActivateParticipation(session, versionId);

            var bot = bots[botCursor++ % bots.Length];
            try
            {
                server.ActivateParticipation(bot.Session, bot.VersionId);
                return RunBattle(FindMatch(session, bot.Session));
            }
            finally
            {
                server.StopParticipation(bot.Session);
                server.StopParticipation(session);
            }
        }
    }

    private MatchAssignment FindMatch(LoginSession human, LoginSession bot)
    {
        var outcome = server.RunMatchmaking();
        if (outcome.Kind == MatchmakingKind.Assigned)
            return outcome.Combat!;

        var proposal = outcome.Proposal!;
        server.AcceptProposal(bot, proposal.ProposalId);
        return server.AcceptProposal(human, proposal.ProposalId).Combat!;
    }

    private ArenaBattle RunBattle(MatchAssignment assigned)
    {
        var matchId = assigned.MatchId;
        server.StartCombat(matchId);
        var frames = new List<ArenaBattleFrame>();
        using var subscription = server.SubscribeToBattle(matchId, new FrameObserver(frames));
        frames.Add(new ArenaBattleFrame(subscription.InitialSnapshot.Step, subscription.InitialSnapshot));

        for (var turn = 0; turn < maxTurns && server.GetBattle(matchId).State == MatchState.Running; turn++)
            server.ExecuteCombatTurn(matchId);

        var finished = server.GetBattle(matchId).State == MatchState.Completed;
        return new ArenaBattle(
            matchId,
            finished,
            finished ? server.GetBattleResult(matchId) : null,
            frames,
            [server.GetPlayer(assigned.Player1Id), server.GetPlayer(assigned.Player2Id)],
            finished ? string.Empty : "Бой не завершён за отведённое число ходов.");
    }

    private (LoginSession Session, int VersionId) CreateBot(string login, string source, string[] scenarioIds)
    {
        server.RegisterPlayer(login, login, 1500);
        var session = server.Login(login, login);
        var revision = server.UploadProgram(session, Language, source);
        server.SelectRules(session, scenarioIds);
        return (session, revision.VersionId);
    }

    private LoginSession RequireSession(string token)
    {
        if (!sessions.TryGetValue(token, out var session))
            throw new ArenaException("Сессия не найдена, войдите заново.");

        return session;
    }

    private ArenaSession Attach(LoginSession session, PlayerProfile player)
    {
        var token = session.Token.ToString("N");
        sessions[token] = session;
        return new ArenaSession(token, player);
    }

    private sealed class FrameObserver(List<ArenaBattleFrame> frames) : ISpectator
    {
        public void OnUpdate(SpectateUpdate update) => frames.Add(new ArenaBattleFrame(update.Snapshot.Step, update.Snapshot));
    }
}
