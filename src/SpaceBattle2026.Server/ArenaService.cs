using System.Collections.Concurrent;
using System.Threading.Channels;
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

public sealed record CancelRequest(string Token);

public sealed class ArenaException(string message) : Exception(message);

public sealed class ArenaService
{
    public const int DefaultMaxTurns = 60;
    public const int StreamIdOffset = 1000;
    public const int DefaultTurnDelayMilliseconds = 350;
    public const int DefaultStartDelayMilliseconds = 1000;
    private const string Language = RoslynProgramRunner.DefaultLanguage;

    private readonly GameServer server = new();
    private readonly int maxTurns;
    private readonly int turnDelayMilliseconds;
    private readonly int startDelayMilliseconds;
    private readonly ConcurrentDictionary<int, ArenaLiveStream> streams = new();
    private readonly object gate = new();
    private readonly Dictionary<string, LoginSession> sessions = new();
    private readonly (ArenaScenario Info, RuleSet Rules)[] scenarios;
    private readonly Dictionary<string, List<WaitingPlayer>> waiting = new();

    public ArenaService(int maxTurns = DefaultMaxTurns, int turnDelayMilliseconds = DefaultTurnDelayMilliseconds,
        int startDelayMilliseconds = DefaultStartDelayMilliseconds)
    {
        this.maxTurns = maxTurns;
        this.turnDelayMilliseconds = turnDelayMilliseconds;
        this.startDelayMilliseconds = startDelayMilliseconds;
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
            (new ArenaScenario("meteors", "Метеоритный пояс", "Стандартное поле 16×16 со случайными метеоритами: уклоняйтесь, стреляйте и не стойте на пути камней."),
                new RuleSet("meteors", "Метеоритный пояс", (first, second) => new CombatSettings
                {
                    Width = 16,
                    Height = 16,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MovementFuelCost = 1,
                    MissileAmmoCost = 1,
                    AsteroidSpawnPeriod = 1,
                    AsteroidSeeds = RandomAsteroidSeeds(),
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

    public async Task<ArenaBattle> BattleAsync(string token, string scenarioId, int versionId)
    {
        WaitingPlayer? partner = null;
        WaitingPlayer? waiter = null;
        LoginSession session;
        lock (gate)
        {
            session = RequireSession(token);
            if (!scenarios.Any(item => item.Info.Id == scenarioId))
                throw new ArenaException("Сценарий не найден.");

            server.SelectRules(session, [scenarioId]);
            server.ActivateParticipation(session, versionId);
            if (!waiting.TryGetValue(scenarioId, out var queue))
            {
                queue = [];
                waiting.Add(scenarioId, queue);
            }

            partner = queue.Find(item => item.Session.PlayerId != session.PlayerId);
            if (partner is null)
            {
                waiter = new WaitingPlayer(session, versionId);
                queue.Add(waiter);
            }
            else
            {
                queue.Remove(partner);
            }
        }

        if (waiter is not null)
            return await waiter.Completion.Task;

        ArenaBattle result;
        lock (gate)
        {
            try
            {
                server.ActivateParticipation(partner!.Session, partner.VersionId);
                result = RunBattle(FindMatch(partner.Session, session));
            }
            finally
            {
                server.StopParticipation(partner!.Session);
                server.StopParticipation(session);
            }
        }

        partner!.Completion.TrySetResult(result);
        return result;
    }


    public void CancelSearch(string token)
    {
        lock (gate)
        {
            var session = RequireSession(token);
            foreach (var queue in waiting.Values)
            {
                for (var index = queue.Count - 1; index >= 0; index--)
                {
                    if (queue[index].Session.PlayerId != session.PlayerId)
                        continue;

                    var waiter = queue[index];
                    queue.RemoveAt(index);
                    waiter.Completion.TrySetException(new ArenaException("Поиск отменён."));
                }
            }

            server.StopParticipation(session);
        }
    }

    private static AsteroidSeed[] RandomAsteroidSeeds()
    {
        var seeds = new AsteroidSeed[24];
        for (var index = 0; index < seeds.Length; index++)
        {
            var edge = Random.Shared.Next(16 * 4);
            seeds[index] = edge switch
            {
                < 16 => new AsteroidSeed(new IntVector(edge, 0), Math.PI / 2),
                < 32 => new AsteroidSeed(new IntVector(edge - 16, 15), -Math.PI / 2),
                < 48 => new AsteroidSeed(new IntVector(0, edge - 32), 0d),
                _ => new AsteroidSeed(new IntVector(15, edge - 48), Math.PI)
            };
        }

        return seeds;
    }

    private MatchAssignment FindMatch(LoginSession first, LoginSession second)
    {
        var outcome = server.RunMatchmaking();
        if (outcome.Kind == MatchmakingKind.Assigned)
            return outcome.Combat!;

        var proposal = outcome.Proposal!;
        server.AcceptProposal(first, proposal.ProposalId);
        return server.AcceptProposal(second, proposal.ProposalId).Combat!;
    }

    private ArenaBattle RunBattle(MatchAssignment assigned)
    {
        var matchId = assigned.MatchId;
        var initial = server.StartCombat(matchId);
        var live = new ArenaLiveStream(assigned.Player1Id, assigned.Player2Id, StreamIdOffset + matchId, initial);
        streams[live.StreamId] = live;
        var frames = new List<ArenaBattleFrame>();
        using var subscription = server.SubscribeToBattle(matchId, new FrameObserver(frames, snapshot => Publish(live, snapshot)));
        frames.Add(new ArenaBattleFrame(subscription.InitialSnapshot.Step, subscription.InitialSnapshot));
        if (startDelayMilliseconds > 0)
            Thread.Sleep(startDelayMilliseconds);

        for (var turn = 0; turn < maxTurns && server.GetBattle(matchId).State == MatchState.Running; turn++)
        {
            server.ExecuteCombatTurn(matchId);
            if (turnDelayMilliseconds > 0 && server.GetBattle(matchId).State == MatchState.Running)
                Thread.Sleep(turnDelayMilliseconds);
        }

        var finished = server.GetBattle(matchId).State == MatchState.Completed;
        FinishStream(live);
        return new ArenaBattle(
            matchId,
            finished,
            finished ? server.GetBattleResult(matchId) : null,
            frames,
            [server.GetPlayer(assigned.Player1Id), server.GetPlayer(assigned.Player2Id)],
            finished ? string.Empty : "Бой не завершён за отведённое число ходов.");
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

    internal StreamInfo[] Streams() =>
        streams.Values
            .Where(live => live.Current.Snapshot.Status == CombatStatus.InProgress)
            .Select(live => live.Info())
            .ToArray();

    internal bool HasStream(int streamId) => streams.ContainsKey(streamId);

    internal bool ConnectViewer(int streamId, ChannelWriter<IServerMessage> output)
    {
        if (!streams.TryGetValue(streamId, out var live))
            return false;

        live.Viewers.TryAdd(output, 0);
        if (output.TryWrite(live.Current))
        {
            if (live.Finished)
                output.TryComplete();

            return true;
        }

        live.Viewers.TryRemove(output, out _);
        return false;
    }

    internal void DisconnectViewer(int streamId, ChannelWriter<IServerMessage> output)
    {
        if (streams.TryGetValue(streamId, out var live))
        {
            live.Viewers.TryRemove(output, out _);
            output.TryComplete();
        }
    }

    internal StreamView? FindStream(int streamId) =>
        streams.TryGetValue(streamId, out var live)
            ? new StreamView(live.Info(), live.Snapshot)
            : null;

    private static void FinishStream(ArenaLiveStream live)
    {
        live.Finished = true;
        foreach (var viewer in live.Viewers.Keys)
            viewer.TryComplete();

        live.Viewers.Clear();
    }

    private static void Publish(ArenaLiveStream live, CombatSnapshot snapshot)
    {
        var message = new GameSnapshot(live.StreamId, snapshot.Step, snapshot);
        live.Current = message;
        foreach (var viewer in live.Viewers.Keys)
        {
            if (viewer.TryWrite(message))
                continue;

            live.Viewers.TryRemove(viewer, out _);
            viewer.TryComplete();
        }
    }

    private sealed class WaitingPlayer(LoginSession session, int versionId)
    {
        public LoginSession Session { get; } = session;
        public int VersionId { get; } = versionId;
        public TaskCompletionSource<ArenaBattle> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private sealed class ArenaLiveStream(int firstPlayerId, int secondPlayerId, int streamId, CombatSnapshot initial)
    {
        public int FirstPlayerId { get; } = firstPlayerId;
        public int SecondPlayerId { get; } = secondPlayerId;
        public int StreamId { get; } = streamId;
        public GameSnapshot Current { get; set; } = new(streamId, initial.Step, initial);
        public bool Finished { get; set; }
        public ConcurrentDictionary<ChannelWriter<IServerMessage>, byte> Viewers { get; } = new();
        public CombatSnapshot Snapshot => Current.Snapshot;
        public StreamInfo Info() =>
            new(StreamId, Current.Step, Current.Snapshot.Status.ToString(), FirstPlayerId, SecondPlayerId, Current.Snapshot.WinnerPlayerId);
    }

    private sealed class FrameObserver(List<ArenaBattleFrame> frames, Action<CombatSnapshot> onSnapshot) : ISpectator
    {
        public void OnUpdate(SpectateUpdate update)
        {
            frames.Add(new ArenaBattleFrame(update.Snapshot.Step, update.Snapshot));
            onSnapshot(update.Snapshot);
        }
    }
}
