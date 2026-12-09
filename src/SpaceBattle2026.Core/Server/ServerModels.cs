namespace SpaceBattle2026.Core;

public sealed record PlayerProfile(int PlayerId, string Login, int Rating);

public sealed record LoginSession(Guid Token, int PlayerId, string Login);

public enum ProgramStatus
{
    Admitted,
    Rejected
}

public sealed record ProgramRevision(
    int VersionId,
    int PlayerId,
    string Language,
    string SourceCode,
    ProgramStatus Status,
    IReadOnlyList<string> RejectionReasons);

public sealed record RuleSet(
    string Id,
    string Name,
    Func<int, int, CombatSettings> CreateBattleConfig,
    bool AllowDeclineOnRatingGap = false,
    double MaxRatingGapRatio = 0.5);

public enum ProposalStatus
{
    Pending,
    Accepted,
    Declined,
    Cancelled
}

public sealed record MatchOffer(
    int ProposalId,
    string RuleSetId,
    int Player1Id,
    int Player1VersionId,
    int Player2Id,
    int Player2VersionId,
    ProposalStatus Status,
    bool Player1Accepted,
    bool Player2Accepted);

public enum MatchmakingKind
{
    NoMatch,
    Proposed,
    Assigned
}

public sealed record MatchmakingOutcome(
    MatchmakingKind Kind,
    MatchOffer? Proposal,
    MatchAssignment? Combat);

public sealed record ProposalDecision(
    MatchOffer Proposal,
    MatchAssignment? Combat);

public enum MatchState
{
    Assigned,
    Running,
    Completed
}

public sealed record MatchAssignment(
    int MatchId,
    string RuleSetId,
    int Player1Id,
    int Player1VersionId,
    int Player2Id,
    int Player2VersionId,
    MatchState State);

public sealed record MatchStatistics(
    int Steps,
    int ExecutedOrders,
    int RejectedOrders,
    int RocketsFired,
    int ShipsDisabled,
    int Player1SurvivingShips,
    int Player2SurvivingShips);

public sealed record MatchResult(
    int MatchId,
    string RuleSetId,
    int Player1Id,
    int Player1VersionId,
    int Player2Id,
    int Player2VersionId,
    CombatStatus Outcome,
    int? WinnerPlayerId,
    MatchStatistics Statistics,
    int Player1RatingBefore,
    int Player1RatingAfter,
    int Player2RatingBefore,
    int Player2RatingAfter);

public sealed record RankingRow(
    int PlayerId,
    string Login,
    int Rating,
    int Wins,
    int Losses,
    int Draws);

public sealed record SpectateUpdate(
    int MatchId,
    CombatSnapshot Snapshot,
    IReadOnlyList<CombatEvent> NewEvents);

public interface ISpectator
{
    void OnUpdate(SpectateUpdate update);
}

public sealed class SpectateSubscription : IDisposable
{
    private Action? unsubscribe;

    internal SpectateSubscription(int matchId, CombatSnapshot initialSnapshot, Action unsubscribe)
    {
        MatchId = matchId;
        InitialSnapshot = initialSnapshot;
        this.unsubscribe = unsubscribe;
    }

    public int MatchId { get; }
    public CombatSnapshot InitialSnapshot { get; }

    public void Dispose()
    {
        var action = unsubscribe;
        if (action is null)
            return;

        unsubscribe = null;
        action();
    }
}
