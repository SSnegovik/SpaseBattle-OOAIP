namespace SpaceBattle2026.Core;

public sealed partial class GameServer
{
    public MatchmakingOutcome RunMatchmaking()
    {
        var occupied = new HashSet<int>();
        foreach (var offer in offers.Values)
        {
            if (offer.Status != ProposalStatus.Pending)
                continue;

            occupied.Add(offer.Player1Id);
            occupied.Add(offer.Player2Id);
        }

        var pool = new List<MatchCandidate>();
        var ordered = lobbyEntries.Values.OrderBy(entry => entry.PlayerId).ToArray();
        foreach (var first in ordered)
        {
            if (occupied.Contains(first.PlayerId))
                continue;

            foreach (var second in ordered)
            {
                if (second.PlayerId <= first.PlayerId || occupied.Contains(second.PlayerId))
                    continue;

                var sharedRule = second.AllowedRuleSetIds.FirstOrDefault(first.AllowedRuleSetIds.Contains);
                if (sharedRule is null)
                    continue;

                pool.Add(new MatchCandidate(
                    first,
                    second,
                    rulesets[sharedRule],
                    rejectedPairs.Contains(PairKey(first.PlayerId, second.PlayerId)),
                    CountPreviousMatches(first.PlayerId, second.PlayerId),
                    Math.Abs(accounts[first.PlayerId].Rating - accounts[second.PlayerId].Rating)));
            }
        }

        if (pool.Count == 0)
            return new MatchmakingOutcome(MatchmakingKind.NoMatch, null, null);

        pool.Sort(CompareCandidates);
        var best = pool[0];

        if (gapPolicy.RequiresProposal(best.RuleSet, accounts[best.First.PlayerId].Rating, accounts[best.Second.PlayerId].Rating))
        {
            var proposal = new ProposalState(
                offerSequence++,
                best.RuleSet,
                best.First.PlayerId,
                best.First.ProgramVersionId,
                best.Second.PlayerId,
                best.Second.ProgramVersionId);
            offers.Add(proposal.ProposalId, proposal);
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

    private static int CompareCandidates(MatchCandidate left, MatchCandidate right)
    {
        var declineOrder = left.PreviouslyDeclined.CompareTo(right.PreviouslyDeclined);
        if (declineOrder != 0)
            return declineOrder;

        var historyOrder = left.PreviousMatches.CompareTo(right.PreviousMatches);
        if (historyOrder != 0)
            return historyOrder;

        var ratingOrder = left.RatingDiff.CompareTo(right.RatingDiff);
        if (ratingOrder != 0)
            return ratingOrder;

        var firstOrder = left.First.PlayerId.CompareTo(right.First.PlayerId);
        return firstOrder != 0
            ? firstOrder
            : left.Second.PlayerId.CompareTo(right.Second.PlayerId);
    }

    public ProposalDecision AcceptProposal(LoginSession session, int proposalId)
    {
        var playerId = RequirePlayerId(session);
        var proposal = offers[proposalId];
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
        var proposal = offers[proposalId];
        if (proposal.Status != ProposalStatus.Pending || !proposal.Involves(playerId))
            throw new InvalidOperationException("Proposal is not pending for this player.");

        proposal.Status = ProposalStatus.Declined;
        rejectedPairs.Add(PairKey(proposal.Player1Id, proposal.Player2Id));
        return proposal.ToModel();
    }

    public MatchOffer GetProposal(int proposalId) => offers[proposalId].ToModel();

    public MatchAssignment GetBattle(int matchId) => matches[matchId].ToInfo();

    public IReadOnlyList<MatchAssignment> GetPlayerBattles(int playerId) =>
        matches.Values
            .Where(match => match.Player1Id == playerId || match.Player2Id == playerId)
            .OrderBy(match => match.MatchId)
            .Select(match => match.ToInfo())
            .ToArray();

}
