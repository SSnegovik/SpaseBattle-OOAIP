using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class ObservationAndRatingTests
{
    private const string DoubleFireProgram = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class DoubleFireAgent : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ownShip = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                return
                [
                    CombatOrder.Fire(playerId, ownShip.VesselId),
                    CombatOrder.Fire(playerId, ownShip.VesselId),
                    CombatOrder.Fire(playerId, ownShip.VesselId)
                ];
            }
        }
        """;

    [Fact]
    public void ObserverReceivesSnapshotAndIsolatedUpdatesUntilUnsubscribe()
    {
        var server = new GameServer();
        server.RegisterRuleSet(MatchmakingAndServerTests.CreateDuelRule("duel"));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw", 1000).Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw", 1000).Login, "pw");
        var p3 = server.Login(server.RegisterPlayer("p3", "pw", 1000).Login, "pw");
        var p4 = server.Login(server.RegisterPlayer("p4", "pw", 1000).Login, "pw");

        foreach (var session in new[] { p1, p2, p3, p4 })
        {
            server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
            server.SelectRules(session, ["duel"]);
            server.ActivateParticipation(session);
        }

        var battle1 = server.RunMatchmaking().Combat!;
        server.StopParticipation(p1);
        server.StopParticipation(p2);
        var battle2 = server.RunMatchmaking().Combat!;

        server.StartCombat(battle1.MatchId);
        server.StartCombat(battle2.MatchId);

        var observer1 = new RecordingObserver();
        var observer2 = new RecordingObserver();
        var sub1 = server.SubscribeToBattle(battle1.MatchId, observer1);
        using var sub2 = server.SubscribeToBattle(battle2.MatchId, observer2);

        Assert.Equal(battle1.MatchId, sub1.MatchId);
        Assert.Equal(0, sub1.InitialSnapshot.Step);
        Assert.Equal(2, sub1.InitialSnapshot.Vessels.Count);
        Assert.Equal(battle2.MatchId, sub2.MatchId);
        Assert.Equal(0, sub2.InitialSnapshot.Step);

        server.ExecuteCombatTurn(battle1.MatchId);

        var firstUpdate = Assert.Single(observer1.Updates);
        Assert.Equal(battle1.MatchId, firstUpdate.MatchId);
        Assert.Equal(1, firstUpdate.Snapshot.Step);
        Assert.NotEmpty(firstUpdate.NewEvents);
        Assert.Empty(observer2.Updates);

        sub1.Dispose();
        sub1.Dispose();

        server.ExecuteCombatTurn(battle1.MatchId);
        Assert.Single(observer1.Updates);

        server.ExecuteCombatTurn(battle2.MatchId);
        Assert.Single(observer2.Updates);
        Assert.Equal(battle2.MatchId, observer2.Updates[0].MatchId);
    }

    [Fact]
    public void UpdatesRatingsHistoryAndLeaderboardIdempotentlyAndUsesHistoryInMatchmaking()
    {
        var server = new GameServer();
        server.RegisterRuleSet(MatchmakingAndServerTests.CreateDuelRule("duel"));

        var alice = server.Login(server.RegisterPlayer("alice", "pw", 1000).Login, "pw");
        var bob = server.Login(server.RegisterPlayer("bob", "pw", 1000).Login, "pw");
        var charlie = server.Login(server.RegisterPlayer("charlie", "pw", 1040).Login, "pw");

        var aliceRotate = server.UploadProgram(alice, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        var bobFire = server.UploadProgram(bob, RoslynProgramRunner.DefaultLanguage, DoubleFireProgram);
        var charlieFire = server.UploadProgram(charlie, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidFireProgram);

        server.SelectRules(alice, ["duel"]);
        server.SelectRules(bob, ["duel"]);
        server.ActivateParticipation(alice, aliceRotate.VersionId);
        server.ActivateParticipation(bob, bobFire.VersionId);

        var battle1 = server.RunMatchmaking().Combat!;
        server.StartCombat(battle1.MatchId);
        var result1 = server.RunBattleToCompletion(battle1.MatchId);

        Assert.Equal((CombatStatus.Won, bob.PlayerId), (result1.Outcome, result1.WinnerPlayerId));
        Assert.Equal((1000, 984, 1000, 1016),
            (result1.Player1RatingBefore, result1.Player1RatingAfter, result1.Player2RatingBefore, result1.Player2RatingAfter));
        Assert.Equal(1, result1.Statistics.RejectedOrders);
        Assert.Equal((2, 0, 1), (result1.Statistics.RocketsFired, result1.Statistics.Player1SurvivingShips, result1.Statistics.Player2SurvivingShips));

        var repeatedComplete = server.CompleteBattle(battle1.MatchId);
        var fetched = server.GetBattleResult(battle1.MatchId);
        Assert.Equal(result1, repeatedComplete);
        Assert.Equal(result1, fetched);
        Assert.Single(server.GetMatchHistory());
        Assert.Equal(1, server.CountPreviousMatches(alice.PlayerId, bob.PlayerId));
        Assert.Equal(1, server.CountPreviousMatches(bob.PlayerId, alice.PlayerId));
        Assert.Equal(984, server.GetPlayer(alice.PlayerId).Rating);
        Assert.Equal(1016, server.GetPlayer(bob.PlayerId).Rating);

        server.SelectRules(charlie, ["duel"]);
        server.ActivateParticipation(charlie, charlieFire.VersionId);

        var nextMatch = server.RunMatchmaking();
        Assert.Equal(MatchmakingKind.Assigned, nextMatch.Kind);
        Assert.Equal((bob.PlayerId, charlie.PlayerId), (nextMatch.Combat!.Player1Id, nextMatch.Combat.Player2Id));

        server.StartCombat(nextMatch.Combat.MatchId);
        var drawResult = server.RunBattleToCompletion(nextMatch.Combat.MatchId);
        Assert.Equal((CombatStatus.Draw, (int?)null), (drawResult.Outcome, drawResult.WinnerPlayerId));
        Assert.Equal((0, 0), (drawResult.Statistics.Player1SurvivingShips, drawResult.Statistics.Player2SurvivingShips));
        Assert.True(drawResult.Player1RatingAfter > drawResult.Player1RatingBefore);
        Assert.True(drawResult.Player2RatingAfter < drawResult.Player2RatingBefore);

        var leaderboard = server.GetLeaderboard();
        Assert.Equal(3, leaderboard.Count);
        Assert.Equal(charlie.PlayerId, leaderboard[0].PlayerId);
        Assert.Equal((0, 0, 1), (leaderboard[0].Wins, leaderboard[0].Losses, leaderboard[0].Draws));
        Assert.Equal(bob.PlayerId, leaderboard[1].PlayerId);
        Assert.Equal((1, 0, 1), (leaderboard[1].Wins, leaderboard[1].Losses, leaderboard[1].Draws));
        Assert.Equal(alice.PlayerId, leaderboard[2].PlayerId);
        Assert.Equal((0, 1, 0), (leaderboard[2].Wins, leaderboard[2].Losses, leaderboard[2].Draws));

        server.StopParticipation(bob);
        var rematch = server.RunMatchmaking();
        Assert.Equal((alice.PlayerId, charlie.PlayerId), (rematch.Combat!.Player1Id, rematch.Combat.Player2Id));
    }

    [Fact]
    public void SupportsReplacingRatingCalculatorAndGapPolicyWithoutModifyingServer()
    {
        var server = new GameServer(
            ratingCalculator: new FixedDeltaRatingCalculator(100),
            ratingGapPolicy: new AlwaysProposeGapPolicy());
        server.RegisterRuleSet(MatchmakingAndServerTests.CreateDuelRule("duel"));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw", 1000).Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw", 1000).Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidFireProgram);
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.SelectRules(p1, ["duel"]);
        server.SelectRules(p2, ["duel"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);

        var proposal = server.RunMatchmaking().Proposal!;
        server.AcceptProposal(p1, proposal.ProposalId);
        var match = server.AcceptProposal(p2, proposal.ProposalId).Combat!;

        server.StartCombat(match.MatchId);
        var result = server.RunBattleToCompletion(match.MatchId);

        Assert.Equal((1100, 900), (result.Player1RatingAfter, result.Player2RatingAfter));
        Assert.Equal((1100, 900), (server.GetPlayer(p1.PlayerId).Rating, server.GetPlayer(p2.PlayerId).Rating));
    }

    private sealed class FixedDeltaRatingCalculator(int delta) : IRatingFormula
    {
        public (int Player1Rating, int Player2Rating) Calculate(
            int player1Rating,
            int player2Rating,
            CombatStatus outcome,
            int? winnerPlayerId,
            int player1Id) =>
            (player1Rating + delta, player2Rating - delta);
    }

    private sealed class AlwaysProposeGapPolicy : IGapPolicy
    {
        public bool RequiresProposal(RuleSet ruleSet, int firstRating, int secondRating) => true;
    }

    internal sealed class RecordingObserver : ISpectator
    {
        public List<SpectateUpdate> Updates { get; } = [];

        public void OnUpdate(SpectateUpdate update) => Updates.Add(update);
    }
}
