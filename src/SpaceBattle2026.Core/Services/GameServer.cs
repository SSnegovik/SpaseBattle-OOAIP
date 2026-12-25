namespace SpaceBattle2026.Core;

public sealed partial class GameServer
{
    private readonly IProgramRunner programRunner;
    private readonly IRatingFormula ratingFormula;
    private readonly IGapPolicy gapPolicy;
    private readonly Dictionary<int, PlayerRecord> accounts = new();
    private readonly Dictionary<string, int> accountIdsByLogin = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<Guid, LoginSession> activeSessions = new();
    private readonly Dictionary<int, ProgramRevision> programRevisions = new();
    private readonly Dictionary<string, RuleSet> rulesets = new(StringComparer.Ordinal);
    private readonly Dictionary<int, HashSet<string>> playerRuleChoices = new();
    private readonly Dictionary<int, MatchmakingEntry> lobbyEntries = new();
    private readonly HashSet<(int MinId, int MaxId)> rejectedPairs = [];
    private readonly Dictionary<int, ProposalState> offers = new();
    private readonly Dictionary<int, BattleHost> matches = new();
    private readonly Dictionary<int, MatchResult> outcomes = new();
    private readonly List<MatchResult> matchHistory = [];

    private int playerSequence = 1;
    private int revisionSequence = 1;
    private int offerSequence = 1;
    private int matchSequence = 1;

    public GameServer(
        IProgramRunner? programRunner = null,
        IRatingFormula? ratingFormula = null,
        IGapPolicy? gapPolicy = null)
    {
        this.programRunner = programRunner ?? new RoslynProgramRunner();
        this.ratingFormula = ratingFormula ?? new ArenaRating();
        this.gapPolicy = gapPolicy ?? new ProportionalGapPolicy();
    }

    public void RegisterRuleSet(RuleSet ruleSet)
    {
        ArgumentNullException.ThrowIfNull(ruleSet);
        if (string.IsNullOrWhiteSpace(ruleSet.Id))
            throw new ArgumentException("Rule set id cannot be empty.", nameof(ruleSet));

        if (ruleSet.AllowDeclineOnRatingGap && (ruleSet.MaxRatingGapRatio <= 0 || ruleSet.MaxRatingGapRatio > 1))
            throw new ArgumentOutOfRangeException(nameof(ruleSet), "MaxRatingGapRatio must be in (0, 1].");

        rulesets.Add(ruleSet.Id, ruleSet);
    }

    public PlayerProfile RegisterPlayer(string login, string password, int initialRating = RatingDefaults.InitialRating)
    {
        if (string.IsNullOrWhiteSpace(login))
            throw new ArgumentException("Login cannot be empty.", nameof(login));

        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("Password cannot be empty.", nameof(password));

        ArgumentOutOfRangeException.ThrowIfNegative(initialRating);
        if (accountIdsByLogin.ContainsKey(login))
            throw new InvalidOperationException($"Login '{login}' is already registered.");

        var playerId = playerSequence++;
        var record = new PlayerRecord(playerId, login, password, initialRating);
        accounts.Add(playerId, record);
        accountIdsByLogin.Add(login, playerId);
        return record.ToAccount();
    }

    public LoginSession Login(string login, string password)
    {
        if (!accountIdsByLogin.TryGetValue(login, out var playerId) || accounts[playerId].Password != password)
            throw new UnauthorizedAccessException("Invalid login or password.");

        var session = new LoginSession(Guid.NewGuid(), playerId, accounts[playerId].Login);
        activeSessions.Add(session.Token, session);
        return session;
    }

    public PlayerProfile GetPlayer(int playerId) => accounts[playerId].ToAccount();

    public ProgramRevision UploadProgram(LoginSession session, string language, string sourceCode)
    {
        var playerId = RequirePlayerId(session);
        var reasons = ValidateProgram(language, sourceCode);
        var status = reasons.Count == 0 ? ProgramStatus.Admitted : ProgramStatus.Rejected;
        var version = new ProgramRevision(revisionSequence++, playerId, language, sourceCode, status, reasons);
        programRevisions.Add(version.VersionId, version);
        return version;
    }

    public ProgramRevision GetProgramVersion(int versionId) => programRevisions[versionId];

    public IReadOnlyList<ProgramRevision> GetPlayerPrograms(int playerId) =>
        programRevisions.Values.Where(version => version.PlayerId == playerId).OrderBy(version => version.VersionId).ToArray();

    public void SelectRules(LoginSession session, IReadOnlyCollection<string> ruleSetIds)
    {
        var playerId = RequirePlayerId(session);
        if (ruleSetIds.Count == 0 || ruleSetIds.Any(id => !rulesets.ContainsKey(id)))
            throw new ArgumentException("At least one registered rule set must be selected.", nameof(ruleSetIds));

        playerRuleChoices[playerId] = new HashSet<string>(ruleSetIds, StringComparer.Ordinal);
    }

    public void ActivateParticipation(LoginSession session, int? programVersionId = null)
    {
        var playerId = RequirePlayerId(session);
        if (!playerRuleChoices.TryGetValue(playerId, out var allowedRules))
            throw new InvalidOperationException("Player must select allowed rules before activating participation.");

        var version = ResolveAdmittedVersion(playerId, programVersionId);
        ClearDeclinedPairs(playerId);
        lobbyEntries[playerId] = new MatchmakingEntry(
            playerId,
            version.VersionId,
            allowedRules.OrderBy(id => id, StringComparer.Ordinal).ToArray());
    }

    public void StopParticipation(LoginSession session)
    {
        var playerId = RequirePlayerId(session);
        lobbyEntries.Remove(playerId);
        ClearDeclinedPairs(playerId);
        foreach (var proposal in offers.Values.Where(p => p.Status == ProposalStatus.Pending && p.Involves(playerId)))
            proposal.Status = ProposalStatus.Cancelled;
    }

}
