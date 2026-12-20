namespace SpaceBattle2026.Core;

public sealed partial class GameServer
{
    internal int CountPreviousMatches(int firstPlayerId, int secondPlayerId)
    {
        var (min, max) = PairKey(firstPlayerId, secondPlayerId);
        var count = 0;
        foreach (var record in matchHistory)
        {
            var (recordMin, recordMax) = PairKey(record.Player1Id, record.Player2Id);
            if (recordMin == min && recordMax == max)
                count++;
        }

        return count;
    }

    private static (int MinId, int MaxId) PairKey(int firstPlayerId, int secondPlayerId) =>
        firstPlayerId < secondPlayerId
            ? (firstPlayerId, secondPlayerId)
            : (secondPlayerId, firstPlayerId);

    private void ClearDeclinedPairs(int playerId)
    {
        var stale = rejectedPairs
            .Where(pair => pair.MinId == playerId || pair.MaxId == playerId)
            .ToArray();

        foreach (var pair in stale)
            rejectedPairs.Remove(pair);
    }

    private int RequirePlayerId(LoginSession session)
    {
        if (activeSessions.TryGetValue(session.Token, out var stored) && stored.PlayerId == session.PlayerId)
            return stored.PlayerId;

        throw new UnauthorizedAccessException("Session is not authenticated.");
    }

    private IReadOnlyList<string> ValidateProgram(string language, string sourceCode)
    {
        var launch = programRunner.Launch(language, sourceCode);
        if (!launch.Succeeded)
            return launch.Errors;

        using var session = launch.Session!;
        return InspectProbeSession(session);
    }

    private static IReadOnlyList<string> InspectProbeSession(IPlayerProgramHandle session)
    {
        IReadOnlyList<CombatOrder>? orders;
        try
        {
            orders = session.DecideOrders(1, CreateProbeSnapshot());
        }
        catch (Exception error)
        {
            return [$"Program threw during contract check: {error.Message}"];
        }

        if (orders is null)
            return ["Program returned null instead of an order list."];

        if (orders.Count == 0)
            return ["Program returned an empty order list."];

        foreach (var order in orders)
        {
            if (order.PlayerId != 1 || order.VesselId != 10)
                return ["Program issued an order outside its own ship contract."];
        }

        return [];
    }

    private static CombatSnapshot CreateProbeSnapshot() => new(
        6,
        6,
        0,
        CombatStatus.InProgress,
        null,
        [
            new VesselSnapshot(10, 1, new(1, 1), 0d, new(1, 0), 3, 2, false, true),
            new VesselSnapshot(20, 2, new(4, 4), Math.PI, new(-1, 0), 3, 2, false, true)
        ],
        [],
        []);

    private ProgramRevision ResolveAdmittedVersion(int playerId, int? requestedVersionId)
    {
        if (requestedVersionId is int requested)
        {
            if (programRevisions.TryGetValue(requested, out var revision)
                && revision.PlayerId == playerId
                && revision.Status == ProgramStatus.Admitted)
                return revision;

            throw new InvalidOperationException("Requested program version is not an admitted version owned by the player.");
        }

        var admitted = programRevisions.Values
            .Where(revision => revision.PlayerId == playerId && revision.Status == ProgramStatus.Admitted)
            .ToArray();

        if (admitted.Length == 0)
            throw new InvalidOperationException("Player has no admitted program version.");

        return admitted.MaxBy(revision => revision.VersionId)!;
    }

    private BattleHost AssignBattle(
        RuleSet ruleSet,
        int player1Id,
        int player1VersionId,
        int player2Id,
        int player2VersionId)
    {
        var matchId = matchSequence++;
        var config = SnapshotSettings(ruleSet.CreateBattleConfig(player1Id, player2Id));
        var host = new BattleHost(
            matchId,
            ruleSet.Id,
            config,
            player1Id,
            programRevisions[player1VersionId],
            player2Id,
            programRevisions[player2VersionId]);

        matches.Add(matchId, host);
        return host;
    }

    private static CombatSettings SnapshotSettings(CombatSettings source) => source with
    {
        InitialVessels = source.InitialVessels.ToArray(),
        AsteroidSeeds = source.AsteroidSeeds.ToArray(),
        RuleConfigs = source.RuleConfigs is null
            ? null
            : new Dictionary<string, string>(source.RuleConfigs, StringComparer.Ordinal),
        CollisionStrategies = source.CollisionStrategies is null
            ? null
            : new Dictionary<string, Func<IReadOnlyList<Vessel>, ICommand>>(source.CollisionStrategies, StringComparer.Ordinal)
    };

    private static void SubmitProgramOrders(
        BattleHost host,
        Combat match,
        int playerId,
        IPlayerProgramHandle session,
        CombatSnapshot snapshot)
    {
        IReadOnlyList<CombatOrder>? orders;
        try
        {
            orders = session.DecideOrders(playerId, snapshot);
        }
        catch
        {
            host.RejectedOrders++;
            return;
        }

        if (orders is null)
        {
            host.RejectedOrders++;
            return;
        }

        foreach (var order in orders)
        {
            if (order.PlayerId != playerId)
            {
                host.RejectedOrders++;
                continue;
            }

            match.Submit(order);
        }
    }

    private static void NotifyObservers(BattleHost host, int previousEventCount)
    {
        var listeners = host.Observers.ToArray();
        if (listeners.Length == 0)
            return;

        var match = host.Combat!;
        var freshEvents = new List<CombatEvent>();
        for (var index = previousEventCount; index < match.Events.Count; index++)
            freshEvents.Add(match.Events[index]);

        var update = new SpectateUpdate(host.MatchId, match.GetSnapshot(), freshEvents.ToArray());
        foreach (var listener in listeners)
        {
            if (!listener.Active)
                continue;

            try
            {
                listener.Observer.OnUpdate(update);
            }
            catch
            {
                // Delivery failure must not cancel the battle result or other subscribers.
            }
        }
    }

    private sealed class ObserverEntry(ISpectator observer)
    {
        public ISpectator Observer { get; } = observer;
        public bool Active { get; set; } = true;
    }

    private sealed class PlayerRecord
    {
        public PlayerRecord(int playerId, string login, string password, int rating)
        {
            PlayerId = playerId;
            Login = login;
            Password = password;
            Rating = rating;
        }

        public int PlayerId { get; }
        public string Login { get; }
        public string Password { get; }
        public int Rating { get; set; }
        public int Wins { get; set; }
        public int Losses { get; set; }
        public int Draws { get; set; }

        public PlayerProfile ToAccount() => new(PlayerId, Login, Rating);
    }

    private sealed record MatchmakingEntry(int PlayerId, int ProgramVersionId, string[] AllowedRuleSetIds);

    private sealed record MatchCandidate(
        MatchmakingEntry First,
        MatchmakingEntry Second,
        RuleSet RuleSet,
        bool PreviouslyDeclined,
        int PreviousMatches,
        int RatingDiff);

    private sealed class ProposalState
    {
        public ProposalState(
            int proposalId,
            RuleSet ruleSet,
            int player1Id,
            int player1VersionId,
            int player2Id,
            int player2VersionId)
        {
            ProposalId = proposalId;
            RuleSet = ruleSet;
            Player1Id = player1Id;
            Player1VersionId = player1VersionId;
            Player2Id = player2Id;
            Player2VersionId = player2VersionId;
        }

        public int ProposalId { get; }
        public RuleSet RuleSet { get; }
        public int Player1Id { get; }
        public int Player1VersionId { get; }
        public int Player2Id { get; }
        public int Player2VersionId { get; }
        public ProposalStatus Status { get; set; } = ProposalStatus.Pending;
        public bool Player1Accepted { get; set; }
        public bool Player2Accepted { get; set; }

        public bool Involves(int playerId) => playerId == Player1Id || playerId == Player2Id;

        public MatchOffer ToModel() => new(
            ProposalId,
            RuleSet.Id,
            Player1Id,
            Player1VersionId,
            Player2Id,
            Player2VersionId,
            Status,
            Player1Accepted,
            Player2Accepted);
    }

    private sealed class BattleHost
    {
        public BattleHost(
            int matchId,
            string ruleSetId,
            CombatSettings pinnedConfig,
            int player1Id,
            ProgramRevision player1Version,
            int player2Id,
            ProgramRevision player2Version)
        {
            MatchId = matchId;
            RuleSetId = ruleSetId;
            PinnedConfig = pinnedConfig;
            Player1Id = player1Id;
            Player1Version = player1Version;
            Player2Id = player2Id;
            Player2Version = player2Version;
        }

        public int MatchId { get; }
        public string RuleSetId { get; }
        public CombatSettings PinnedConfig { get; }
        public int Player1Id { get; }
        public ProgramRevision Player1Version { get; }
        public int Player2Id { get; }
        public ProgramRevision Player2Version { get; }
        public MatchState State { get; private set; } = MatchState.Assigned;
        public Combat? Combat { get; private set; }
        public IPlayerProgramHandle? Player1Session { get; private set; }
        public IPlayerProgramHandle? Player2Session { get; private set; }
        public List<ObserverEntry> Observers { get; } = [];
        public int ExecutedOrders { get; set; }
        public int RejectedOrders { get; set; }

        public void Start(Combat match, IPlayerProgramHandle player1Session, IPlayerProgramHandle player2Session)
        {
            Combat = match;
            Player1Session = player1Session;
            Player2Session = player2Session;
            State = MatchState.Running;
        }

        public void Finish()
        {
            Player1Session!.Dispose();
            Player2Session!.Dispose();
            State = MatchState.Completed;
        }

        public MatchAssignment ToInfo() => new(
            MatchId,
            RuleSetId,
            Player1Id,
            Player1Version.VersionId,
            Player2Id,
            Player2Version.VersionId,
            State);
    }
}
