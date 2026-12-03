namespace SpaceBattle2026.Core;

public sealed class GameServer
{
    private readonly IProgramRunner runtime;
    private readonly IRatingFormula ratingCalculator;
    private readonly IGapPolicy ratingGapPolicy;
    private readonly Dictionary<int, PlayerRecord> players = new();
    private readonly Dictionary<string, int> playerIdsByLogin = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, LoginSession> sessions = new();
    private readonly Dictionary<int, ProgramRevision> programVersions = new();
    private readonly Dictionary<string, RuleSet> ruleSets = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HashSet<string>> selectedRules = new();
    private readonly Dictionary<int, MatchmakingEntry> activeEntries = new();
    private readonly HashSet<(int MinId, int MaxId)> declinedPairs = [];
    private readonly Dictionary<int, ProposalState> proposals = new();
    private readonly Dictionary<int, BattleHost> battles = new();
    private readonly Dictionary<int, MatchResult> results = new();
    private readonly List<MatchResult> history = [];

    private int nextPlayerId = 1;
    private int nextVersionId = 1;
    private int nextProposalId = 1;
    private int nextBattleId = 1;

    public GameServer(
        IProgramRunner? runtime = null,
        IRatingFormula? ratingCalculator = null,
        IGapPolicy? ratingGapPolicy = null)
    {
        this.runtime = runtime ?? new RoslynProgramRunner();
        this.ratingCalculator = ratingCalculator ?? new EloRating();
        this.ratingGapPolicy = ratingGapPolicy ?? new ProportionalGapPolicy();
    }

    public void RegisterRuleSet(RuleSet ruleSet)
    {
        ArgumentNullException.ThrowIfNull(ruleSet);
        if (string.IsNullOrWhiteSpace(ruleSet.Id))
            throw new ArgumentException("Rule set id cannot be empty.", nameof(ruleSet));

        if (ruleSet.AllowDeclineOnRatingGap && (ruleSet.MaxRatingGapRatio <= 0 || ruleSet.MaxRatingGapRatio > 1))
            throw new ArgumentOutOfRangeException(nameof(ruleSet), "MaxRatingGapRatio must be in (0, 1].");

        ruleSets.Add(ruleSet.Id, ruleSet);
    }

    public PlayerProfile RegisterPlayer(string login, string password, int initialRating = 1000)
    {
        if (string.IsNullOrWhiteSpace(login))
            throw new ArgumentException("Login cannot be empty.", nameof(login));

        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Password cannot be empty.", nameof(password));

        ArgumentOutOfRangeException.ThrowIfNegative(initialRating);
        if (playerIdsByLogin.ContainsKey(login))
            throw new InvalidOperationException($"Login '{login}' is already registered.");

        var playerId = nextPlayerId++;
        var record = new PlayerRecord(playerId, login, password, initialRating);
        players.Add(playerId, record);
        playerIdsByLogin.Add(login, playerId);
        return record.ToAccount();
    }

    public LoginSession Login(string login, string password)
    {
        if (!playerIdsByLogin.TryGetValue(login, out var playerId) || players[playerId].Password != password)
            throw new UnauthorizedAccessException("Invalid login or password.");

        var session = new LoginSession(Guid.NewGuid(), playerId, players[playerId].Login);
        sessions.Add(session.Token, session);
        return session;
    }

    public PlayerProfile GetPlayer(int playerId) => players[playerId].ToAccount();

    public ProgramRevision UploadProgram(LoginSession session, string language, string sourceCode)
    {
        var playerId = RequirePlayerId(session);
        var reasons = ValidateProgram(language, sourceCode);
        var status = reasons.Count == 0 ? ProgramStatus.Admitted : ProgramStatus.Rejected;
        var version = new ProgramRevision(nextVersionId++, playerId, language, sourceCode, status, reasons);
        programVersions.Add(version.VersionId, version);
        return version;
    }

    public ProgramRevision GetProgramVersion(int versionId) => programVersions[versionId];

    public IReadOnlyList<ProgramRevision> GetPlayerPrograms(int playerId) =>
        programVersions.Values.Where(version => version.PlayerId == playerId).OrderBy(version => version.VersionId).ToArray();

    public void SelectRules(LoginSession session, IReadOnlyCollection<string> ruleSetIds)
    {
        var playerId = RequirePlayerId(session);
        if (ruleSetIds.Count == 0 || ruleSetIds.Any(id => !ruleSets.ContainsKey(id)))
            throw new ArgumentException("At least one registered rule set must be selected.", nameof(ruleSetIds));

        selectedRules[playerId] = new HashSet<string>(ruleSetIds, StringComparer.Ordinal);
    }

    public void ActivateParticipation(LoginSession session, int? programVersionId = null)
    {
        var playerId = RequirePlayerId(session);
        if (!selectedRules.TryGetValue(playerId, out var allowedRules))
            throw new InvalidOperationException("Player must select allowed rules before activating participation.");

        var version = ResolveAdmittedVersion(playerId, programVersionId);
        ClearDeclinedPairs(playerId);
        activeEntries[playerId] = new MatchmakingEntry(
            playerId,
            version.VersionId,
            allowedRules.OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    public void StopParticipation(LoginSession session)
    {
        var playerId = RequirePlayerId(session);
        activeEntries.Remove(playerId);
        ClearDeclinedPairs(playerId);
        foreach (var proposal in proposals.Values.Where(p => p.Status == ProposalStatus.Pending && p.Involves(playerId)))
            proposal.Status = ProposalStatus.Cancelled;
    }

    public MatchmakingOutcome RunMatchmaking()
    {
        var busyPlayers = proposals.Values
            .Where(proposal => proposal.Status == ProposalStatus.Pending)
            .SelectMany(proposal => new[] { proposal.Player1Id, proposal.Player2Id })
            .ToHashSet();

        var candidates = activeEntries.Values
            .Where(entry => !busyPlayers.Contains(entry.PlayerId))
            .OrderBy(entry => entry.PlayerId)
            .ToArray();

        MatchCandidate? best = null;
        for (var i = 0; i < candidates.Length; i++)
        {
            for (var j = i + 1; j < candidates.Length; j++)
            {
                var first = candidates[i];
                var second = candidates[j];
                var commonRuleId = first.AllowedRuleSetIds.FirstOrDefault(id => second.AllowedRuleSetIds.Contains(id));
                if (commonRuleId is null)
                    continue;

                var candidate = new MatchCandidate(
                    first,
                    second,
                    ruleSets[commonRuleId],
                    declinedPairs.Contains(PairKey(first.PlayerId, second.PlayerId)),
                    CountPreviousMatches(first.PlayerId, second.PlayerId),
                    Math.Abs(players[first.PlayerId].Rating - players[second.PlayerId].Rating));

                if (best is null || candidate.IsBetterThan(best))
                    best = candidate;
            }
        }

        if (best is null)
            return new MatchmakingOutcome(MatchmakingKind.NoMatch, null, null);

        if (ratingGapPolicy.RequiresProposal(best.RuleSet, players[best.First.PlayerId].Rating, players[best.Second.PlayerId].Rating))
        {
            var proposal = new ProposalState(
                nextProposalId++,
                best.RuleSet,
                best.First.PlayerId,
                best.First.ProgramVersionId,
                best.Second.PlayerId,
                best.Second.ProgramVersionId);
            proposals.Add(proposal.ProposalId, proposal);
            return new MatchmakingOutcome(MatchmakingKind.Proposed, proposal.ToModel(), null);
        }

        var assigned = AssignBattle(
            best.RuleSet,
            best.First.PlayerId,
            best.First.ProgramVersionId,
            best.Second.PlayerId,
            best.Second.ProgramVersionId);
        return new MatchmakingOutcome(MatchmakingKind.Assigned, null, assigned.ToInfo());
    }

    public ProposalDecision AcceptProposal(LoginSession session, int proposalId)
    {
        var playerId = RequirePlayerId(session);
        var proposal = proposals[proposalId];
        if (proposal.Status != ProposalStatus.Pending || !proposal.Involves(playerId))
            throw new InvalidOperationException("Proposal is not pending for this player.");

        if (playerId == proposal.Player1Id)
            proposal.Player1Accepted = true;
        else
            proposal.Player2Accepted = true;

        if (!proposal.Player1Accepted || !proposal.Player2Accepted)
            return new ProposalDecision(proposal.ToModel(), null);

        proposal.Status = ProposalStatus.Accepted;
        var assigned = AssignBattle(
            proposal.RuleSet,
            proposal.Player1Id,
            proposal.Player1VersionId,
            proposal.Player2Id,
            proposal.Player2VersionId);
        return new ProposalDecision(proposal.ToModel(), assigned.ToInfo());
    }

    public MatchOffer DeclineProposal(LoginSession session, int proposalId)
    {
        var playerId = RequirePlayerId(session);
        var proposal = proposals[proposalId];
        if (proposal.Status != ProposalStatus.Pending || !proposal.Involves(playerId))
            throw new InvalidOperationException("Proposal is not pending for this player.");

        proposal.Status = ProposalStatus.Declined;
        declinedPairs.Add(PairKey(proposal.Player1Id, proposal.Player2Id));
        return proposal.ToModel();
    }

    public MatchOffer GetProposal(int proposalId) => proposals[proposalId].ToModel();

    public MatchAssignment GetBattle(int matchId) => battles[matchId].ToInfo();

    public IReadOnlyList<MatchAssignment> GetPlayerBattles(int playerId) =>
        battles.Values
            .Where(match => match.Player1Id == playerId || match.Player2Id == playerId)
            .OrderBy(match => match.MatchId)
            .Select(match => match.ToInfo())
            .ToArray();

    public CombatSnapshot StartCombat(int matchId)
    {
        var host = battles[matchId];
        if (host.State != MatchState.Assigned)
            throw new InvalidOperationException("Combat has already been started.");

        var player1Launch = runtime.Launch(host.Player1Version.Language, host.Player1Version.SourceCode);
        if (!player1Launch.Succeeded)
            throw new InvalidOperationException($"Failed to start player 1 program: {string.Join("; ", player1Launch.Errors)}");

        var player2Launch = runtime.Launch(host.Player2Version.Language, host.Player2Version.SourceCode);
        if (!player2Launch.Succeeded)
        {
            player1Launch.Session!.Dispose();
            throw new InvalidOperationException($"Failed to start player 2 program: {string.Join("; ", player2Launch.Errors)}");
        }

        var match = new Combat(host.PinnedConfig);
        host.Start(match, player1Launch.Session!, player2Launch.Session!);
        return match.GetSnapshot();
    }

    public SpectateSubscription SubscribeToBattle(int matchId, ISpectator observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var host = battles[matchId];
        if (host.Combat is null)
            throw new InvalidOperationException("Combat must be started before observing.");

        host.Observers.Add(observer);
        return new SpectateSubscription(matchId, host.Combat.GetSnapshot(), () => host.Observers.Remove(observer));
    }

    public StepResult ExecuteCombatTurn(int matchId)
    {
        var host = battles[matchId];
        if (host.State != MatchState.Running)
            throw new InvalidOperationException("Combat is not currently running.");

        var match = host.Combat!;
        var eventCursor = match.Events.Count;
        var snapshot = match.GetSnapshot();

        SubmitProgramOrders(host, match, host.Player1Id, host.Player1Session!, snapshot);
        SubmitProgramOrders(host, match, host.Player2Id, host.Player2Session!, snapshot);

        while (match.ProcessNextCommand() is { } outcome)
        {
            if (outcome.Succeeded)
                host.ExecutedOrders++;
            else
                host.RejectedOrders++;
        }

        var stepResult = match.AdvanceStep();
        NotifyObservers(host, eventCursor);

        if (match.Status != CombatStatus.InProgress)
            CompleteBattle(matchId);

        return stepResult;
    }

    public MatchResult RunBattleToCompletion(int matchId, int maxTurns = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTurns);
        var host = battles[matchId];
        for (var turn = 0; turn < maxTurns && host.State == MatchState.Running; turn++)
            ExecuteCombatTurn(matchId);

        return CompleteBattle(matchId);
    }

    public MatchResult CompleteBattle(int matchId)
    {
        if (results.TryGetValue(matchId, out var existing))
            return existing;

        var host = battles[matchId];
        if (host.Combat is null || host.Combat.Status == CombatStatus.InProgress)
            throw new InvalidOperationException("Combat has not finished yet.");

        var match = host.Combat;
        var snapshot = match.GetSnapshot();
        var stats = new MatchStatistics(
            snapshot.Step,
            host.ExecutedOrders,
            host.RejectedOrders,
            match.Events.Count(e => e.Kind == CombatEventKind.RocketFired),
            match.Events.Count(e => e.Kind == CombatEventKind.ShipDisabled),
            snapshot.Vessels.Count(s => s.PlayerId == host.Player1Id && s.IsActive),
            snapshot.Vessels.Count(s => s.PlayerId == host.Player2Id && s.IsActive));

        var player1 = players[host.Player1Id];
        var player2 = players[host.Player2Id];
        var rating1Before = player1.Rating;
        var rating2Before = player2.Rating;

        var (rating1After, rating2After) = ratingCalculator.Calculate(
            rating1Before,
            rating2Before,
            match.Status,
            match.WinnerPlayerId,
            host.Player1Id);

        player1.Rating = rating1After;
        player2.Rating = rating2After;

        if (match.Status == CombatStatus.Draw)
        {
            player1.Draws++;
            player2.Draws++;
        }
        else if (match.WinnerPlayerId == host.Player1Id)
        {
            player1.Wins++;
            player2.Losses++;
        }
        else
        {
            player2.Wins++;
            player1.Losses++;
        }

        var record = new MatchResult(
            matchId,
            host.RuleSetId,
            host.Player1Id,
            host.Player1Version.VersionId,
            host.Player2Id,
            host.Player2Version.VersionId,
            match.Status,
            match.WinnerPlayerId,
            stats,
            rating1Before,
            player1.Rating,
            rating2Before,
            player2.Rating);

        results.Add(matchId, record);
        history.Add(record);
        host.Finish();
        return record;
    }

    public MatchResult GetBattleResult(int matchId) => results[matchId];

    public IReadOnlyList<MatchResult> GetMatchHistory() => history.ToArray();

    public IReadOnlyList<RankingRow> GetLeaderboard() =>
        players.Values
            .OrderByDescending(player => player.Rating)
            .ThenByDescending(player => player.Wins)
            .ThenBy(player => player.PlayerId)
            .Select(player => new RankingRow(player.PlayerId, player.Login, player.Rating, player.Wins, player.Losses, player.Draws))
            .ToArray();

    internal int CountPreviousMatches(int firstPlayerId, int secondPlayerId)
    {
        var (min, max) = PairKey(firstPlayerId, secondPlayerId);
        return history.Count(record =>
            Math.Min(record.Player1Id, record.Player2Id) == min
            && Math.Max(record.Player1Id, record.Player2Id) == max);
    }

    private static (int MinId, int MaxId) PairKey(int firstPlayerId, int secondPlayerId) =>
        (Math.Min(firstPlayerId, secondPlayerId), Math.Max(firstPlayerId, secondPlayerId));

    private void ClearDeclinedPairs(int playerId) =>
        declinedPairs.RemoveWhere(pair => pair.MinId == playerId || pair.MaxId == playerId);

    private int RequirePlayerId(LoginSession session)
    {
        if (!sessions.TryGetValue(session.Token, out var stored) || stored.PlayerId != session.PlayerId)
            throw new UnauthorizedAccessException("Session is not authenticated.");

        return stored.PlayerId;
    }

    private IReadOnlyList<string> ValidateProgram(string language, string sourceCode)
    {
        var launch = runtime.Launch(language, sourceCode);
        if (!launch.Succeeded)
            return launch.Errors;

        using var session = launch.Session!;
        var probeSnapshot = CreateProbeSnapshot();
        IReadOnlyList<CombatOrder> probeOrders;
        try
        {
            probeOrders = session.DecideOrders(1, probeSnapshot);
        }
        catch (Exception error)
        {
            return [$"Program threw during contract check: {error.Message}"];
        }

        if (probeOrders is null)
            return ["Program returned null instead of an order list."];

        foreach (var order in probeOrders)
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
        if (requestedVersionId is int versionId)
        {
            if (!programVersions.TryGetValue(versionId, out var version)
                || version.PlayerId != playerId
                || version.Status != ProgramStatus.Admitted)
                throw new InvalidOperationException("Requested program version is not an admitted version owned by the player.");

            return version;
        }

        return programVersions.Values
            .Where(version => version.PlayerId == playerId && version.Status == ProgramStatus.Admitted)
            .OrderByDescending(version => version.VersionId)
            .FirstOrDefault()
            ?? throw new InvalidOperationException("Player has no admitted program version.");
    }

    private BattleHost AssignBattle(
        RuleSet ruleSet,
        int player1Id,
        int player1VersionId,
        int player2Id,
        int player2VersionId)
    {
        var matchId = nextBattleId++;
        var pinnedConfig = ruleSet.CreateBattleConfig(player1Id, player2Id);
        var host = new BattleHost(
            matchId,
            ruleSet.Id,
            pinnedConfig,
            player1Id,
            programVersions[player1VersionId],
            player2Id,
            programVersions[player2VersionId]);
        battles.Add(matchId, host);
        return host;
    }

    private static void SubmitProgramOrders(
        BattleHost host,
        Combat match,
        int playerId,
        IPlayerProgramHandle session,
        CombatSnapshot snapshot)
    {
        IReadOnlyList<CombatOrder>? decided;
        try
        {
            decided = session.DecideOrders(playerId, snapshot);
        }
        catch
        {
            host.RejectedOrders++;
            return;
        }

        if (decided is null)
        {
            host.RejectedOrders++;
            return;
        }

        foreach (var order in decided)
            match.Submit(order);
    }

    private static void NotifyObservers(BattleHost host, int previousEventCount)
    {
        if (host.Observers.Count == 0)
            return;

        var match = host.Combat!;
        var newEvents = match.Events.Skip(previousEventCount).ToArray();
        var update = new SpectateUpdate(host.MatchId, match.GetSnapshot(), newEvents);
        foreach (var observer in host.Observers.ToArray())
            observer.OnUpdate(update);
    }

    private sealed class PlayerRecord(int playerId, string login, string password, int rating)
    {
        public int PlayerId { get; } = playerId;
        public string Login { get; } = login;
        public string Password { get; } = password;
        public int Rating { get; set; } = rating;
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
        int RatingDiff)
    {
        public bool IsBetterThan(MatchCandidate other) =>
            PreviouslyDeclined != other.PreviouslyDeclined
                ? !PreviouslyDeclined
                : PreviousMatches != other.PreviousMatches
                    ? PreviousMatches < other.PreviousMatches
                    : RatingDiff < other.RatingDiff;
    }

    private sealed class ProposalState(
        int proposalId,
        RuleSet ruleSet,
        int player1Id,
        int player1VersionId,
        int player2Id,
        int player2VersionId)
    {
        public int ProposalId { get; } = proposalId;
        public RuleSet RuleSet { get; } = ruleSet;
        public int Player1Id { get; } = player1Id;
        public int Player1VersionId { get; } = player1VersionId;
        public int Player2Id { get; } = player2Id;
        public int Player2VersionId { get; } = player2VersionId;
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

    private sealed class BattleHost(
        int matchId,
        string ruleSetId,
        CombatSettings pinnedConfig,
        int player1Id,
        ProgramRevision player1Version,
        int player2Id,
        ProgramRevision player2Version)
    {
        public int MatchId { get; } = matchId;
        public string RuleSetId { get; } = ruleSetId;
        public CombatSettings PinnedConfig { get; } = pinnedConfig;
        public int Player1Id { get; } = player1Id;
        public ProgramRevision Player1Version { get; } = player1Version;
        public int Player2Id { get; } = player2Id;
        public ProgramRevision Player2Version { get; } = player2Version;
        public MatchState State { get; private set; } = MatchState.Assigned;
        public Combat? Combat { get; private set; }
        public IPlayerProgramHandle? Player1Session { get; private set; }
        public IPlayerProgramHandle? Player2Session { get; private set; }
        public List<ISpectator> Observers { get; } = [];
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
