using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class MatchmakingAndServerTests
{
    internal const string ValidRotateProgram = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class RotateAgent : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
            }
        }
        """;

    internal const string ValidFireProgram = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class FireAgent : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                return [CombatOrder.Fire(playerId, ship.VesselId)];
            }
        }
        """;

    internal const string ValidMoveProgram = """
        using System.Collections.Generic;
        using System.Linq;
        using SpaceBattle2026.Core;

        public sealed class MoveAgent : IPlayerProgram
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                var ship = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                return [CombatOrder.Move(playerId, ship.VesselId)];
            }
        }
        """;

    internal static RuleSet CreateDuelRule(
        string id,
        bool allowDecline = false,
        double maxGap = 0.5,
        HullCollisionMode collision = HullCollisionMode.Destroy) =>
        new(
            id,
            $"Rule {id}",
            (p1, p2) => new CombatSettings
            {
                Width = 6,
                Height = 6,
                VesselSpeed = 1,
                MissileSpeed = 2,
                MissileAmmoCost = 1,
                HullCollisionMode = collision,
                InitialVessels =
                [
                    new VesselSeed(10, p1, new(1, 2), 0d, Fuel: 5, Missiles: 2),
                    new VesselSeed(20, p2, new(3, 2), Math.PI, Fuel: 5, Missiles: 2)
                ]
            },
            allowDecline,
            maxGap);

    [Fact]
    public void RegistersLogsInAndValidatesRealCSharpProgramsForAdmissionOrRejection()
    {
        var runtime = new RoslynProgramRunner();
        Assert.Contains(RoslynProgramRunner.DefaultLanguage, runtime.SupportedLanguages);

        var server = new GameServer(runtime);
        var account = server.RegisterPlayer("alice", "secret", 1050);
        Assert.Equal(("alice", 1050), (account.Login, account.Rating));
        Assert.Equal(account, server.GetPlayer(account.PlayerId));

        var session = server.Login("alice", "secret");
        Assert.Equal((account.PlayerId, "alice"), (session.PlayerId, session.Login));

        var admitted = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, ValidMoveProgram);
        Assert.Equal(ProgramStatus.Admitted, admitted.Status);
        Assert.Empty(admitted.RejectionReasons);
        Assert.Equal(admitted, server.GetProgramVersion(admitted.VersionId));

        var wrongLanguage = server.UploadProgram(session, "Python", "print('hi')");
        Assert.Equal(ProgramStatus.Rejected, wrongLanguage.Status);
        Assert.Contains("Unsupported language", wrongLanguage.RejectionReasons[0]);

        var emptySource = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, "   ");
        Assert.Equal(ProgramStatus.Rejected, emptySource.Status);
        Assert.Contains("empty", emptySource.RejectionReasons[0]);

        var compileError = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, "public class Broken {");
        Assert.Equal(ProgramStatus.Rejected, compileError.Status);
        Assert.NotEmpty(compileError.RejectionReasons);

        var missingContractType = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public abstract class AbstractAgent : IPlayerProgram
            {
                public abstract IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot);
            }
            public sealed class NoDefaultCtorAgent(int x) : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) => [];
            }
            public sealed class UnrelatedClass;
            """);
        Assert.Equal(ProgramStatus.Rejected, missingContractType.Status);
        Assert.Contains("IPlayerProgram", missingContractType.RejectionReasons[0]);

        var ctorThrows = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System;
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public sealed class CrashingCtor : IPlayerProgram
            {
                public CrashingCtor() => throw new InvalidOperationException("startup boom");
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) => [];
            }
            """);
        Assert.Equal(ProgramStatus.Rejected, ctorThrows.Status);
        Assert.Contains("startup boom", ctorThrows.RejectionReasons[0]);

        var runtimeThrows = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System;
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public sealed class CrashingDecide : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                    throw new InvalidOperationException("decide boom");
            }
            """);
        Assert.Equal(ProgramStatus.Rejected, runtimeThrows.Status);
        Assert.Contains("decide boom", runtimeThrows.RejectionReasons[0]);

        var nullOrders = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public sealed class NullOrdersAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) => null!;
            }
            """);
        Assert.Equal(ProgramStatus.Rejected, nullOrders.Status);
        Assert.Contains("null", nullOrders.RejectionReasons[0]);

        var foreignOrder = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public sealed class CheatPlayerAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                    [CombatOrder.Move(999, 10)];
            }
            """);
        Assert.Equal(ProgramStatus.Rejected, foreignOrder.Status);
        Assert.Contains("contract", foreignOrder.RejectionReasons[0]);

        var foreignShip = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;
            public sealed class CheatShipAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                    [CombatOrder.Move(playerId, 20)];
            }
            """);
        Assert.Equal(ProgramStatus.Rejected, foreignShip.Status);
        Assert.Contains("contract", foreignShip.RejectionReasons[0]);

        Assert.Equal(10, server.GetPlayerPrograms(account.PlayerId).Count);
    }

    [Fact]
    public void AutoAssignsClosestRatedCompatiblePlayersWithoutConfirmation()
    {
        var server = new GameServer();
        var standard = CreateDuelRule("standard");
        Assert.Equal("Rule standard", standard.Name);
        server.RegisterRuleSet(standard);
        server.RegisterRuleSet(CreateDuelRule("other"));

        var alice = server.Login(server.RegisterPlayer("alice", "pw", 1000).Login, "pw");
        var bob = server.Login(server.RegisterPlayer("bob", "pw", 1300).Login, "pw");
        var charlie = server.Login(server.RegisterPlayer("charlie", "pw", 1020).Login, "pw");
        var dave = server.Login(server.RegisterPlayer("dave", "pw", 1005).Login, "pw");

        server.UploadProgram(alice, RoslynProgramRunner.DefaultLanguage, ValidMoveProgram);
        server.UploadProgram(bob, RoslynProgramRunner.DefaultLanguage, ValidMoveProgram);
        server.UploadProgram(charlie, RoslynProgramRunner.DefaultLanguage, ValidMoveProgram);
        server.UploadProgram(dave, RoslynProgramRunner.DefaultLanguage, ValidMoveProgram);

        server.SelectRules(alice, ["standard"]);
        server.ActivateParticipation(alice);
        Assert.Equal(MatchmakingKind.NoMatch, server.RunMatchmaking().Kind);

        server.SelectRules(dave, ["other"]);
        server.ActivateParticipation(dave);
        Assert.Equal(MatchmakingKind.NoMatch, server.RunMatchmaking().Kind);

        server.SelectRules(bob, ["standard"]);
        server.SelectRules(charlie, ["standard"]);
        server.ActivateParticipation(bob);
        server.ActivateParticipation(charlie);

        var outcome = server.RunMatchmaking();
        Assert.Equal(MatchmakingKind.Assigned, outcome.Kind);
        Assert.Null(outcome.Proposal);
        var match = outcome.Combat!;
        Assert.Equal("standard", match.RuleSetId);
        Assert.Equal((alice.PlayerId, charlie.PlayerId, MatchState.Assigned),
            (match.Player1Id, match.Player2Id, match.State));
    }

    [Fact]
    public void OffersProposalOnFiftyPercentRatingGapAndReturnsActivePlayersAfterDecline()
    {
        var server = new GameServer();
        server.RegisterRuleSet(CreateDuelRule("ranked-gap", allowDecline: true, maxGap: 0.5));

        var veteran = server.Login(server.RegisterPlayer("veteran", "pw", 1000).Login, "pw");
        var rookie = server.Login(server.RegisterPlayer("rookie", "pw", 500).Login, "pw");
        var zero1 = server.Login(server.RegisterPlayer("zero1", "pw", 0).Login, "pw");
        var zero2 = server.Login(server.RegisterPlayer("zero2", "pw", 0).Login, "pw");

        var vetV1 = server.UploadProgram(veteran, RoslynProgramRunner.DefaultLanguage, ValidFireProgram);
        var rookieV1 = server.UploadProgram(rookie, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.UploadProgram(zero1, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.UploadProgram(zero2, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);

        server.SelectRules(veteran, ["ranked-gap"]);
        server.SelectRules(rookie, ["ranked-gap"]);
        server.ActivateParticipation(veteran, vetV1.VersionId);
        server.ActivateParticipation(rookie, rookieV1.VersionId);

        var firstMatch = server.RunMatchmaking();
        Assert.Equal(MatchmakingKind.Proposed, firstMatch.Kind);
        Assert.Null(firstMatch.Combat);
        var proposal = firstMatch.Proposal!;
        Assert.Equal(("ranked-gap", veteran.PlayerId, vetV1.VersionId, rookie.PlayerId, rookieV1.VersionId),
            (proposal.RuleSetId, proposal.Player1Id, proposal.Player1VersionId, proposal.Player2Id, proposal.Player2VersionId));
        Assert.Equal((ProposalStatus.Pending, false, false),
            (proposal.Status, proposal.Player1Accepted, proposal.Player2Accepted));
        Assert.Equal(proposal, server.GetProposal(proposal.ProposalId));
        Assert.Equal(MatchmakingKind.NoMatch, server.RunMatchmaking().Kind);

        var declined = server.DeclineProposal(veteran, proposal.ProposalId);
        Assert.Equal(ProposalStatus.Declined, declined.Status);

        var secondMatch = server.RunMatchmaking();
        Assert.Equal(MatchmakingKind.Proposed, secondMatch.Kind);
        var secondProposal = secondMatch.Proposal!;

        var halfAccepted = server.AcceptProposal(rookie, secondProposal.ProposalId);
        Assert.Null(halfAccepted.Combat);
        Assert.False(halfAccepted.Proposal.Player1Accepted);
        Assert.True(halfAccepted.Proposal.Player2Accepted);

        var bothAccepted = server.AcceptProposal(veteran, secondProposal.ProposalId);
        Assert.Equal(ProposalStatus.Accepted, bothAccepted.Proposal.Status);
        Assert.True(bothAccepted.Proposal.Player1Accepted);
        Assert.NotNull(bothAccepted.Combat);
        Assert.Equal((vetV1.VersionId, rookieV1.VersionId),
            (bothAccepted.Combat!.Player1VersionId, bothAccepted.Combat.Player2VersionId));

        server.StopParticipation(veteran);
        server.StopParticipation(rookie);
        server.SelectRules(zero1, ["ranked-gap"]);
        server.SelectRules(zero2, ["ranked-gap"]);
        server.ActivateParticipation(zero1);
        server.ActivateParticipation(zero2);
        Assert.Equal(MatchmakingKind.Assigned, server.RunMatchmaking().Kind);
    }

    [Fact]
    public void PinsVersionsAndRulesIsolatesConcurrentBattlesAndContinuesAfterStoppingParticipation()
    {
        var server = new GameServer();
        server.RegisterRuleSet(CreateDuelRule("duel-a"));
        server.RegisterRuleSet(CreateDuelRule("duel-b"));

        var alice = server.Login(server.RegisterPlayer("alice", "pw", 1000).Login, "pw");
        var bob = server.Login(server.RegisterPlayer("bob", "pw", 1000).Login, "pw");
        var carol = server.Login(server.RegisterPlayer("carol", "pw", 1000).Login, "pw");

        var aliceV1 = server.UploadProgram(alice, RoslynProgramRunner.DefaultLanguage, ValidFireProgram);
        var bobV1 = server.UploadProgram(bob, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        var carolV1 = server.UploadProgram(carol, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);

        server.SelectRules(alice, ["duel-a"]);
        server.SelectRules(bob, ["duel-a"]);
        server.ActivateParticipation(alice, aliceV1.VersionId);
        server.ActivateParticipation(bob, bobV1.VersionId);

        var battle1 = server.RunMatchmaking().Combat!;

        var aliceV2 = server.UploadProgram(alice, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.SelectRules(alice, ["duel-b"]);
        server.ActivateParticipation(alice, aliceV2.VersionId);
        server.SelectRules(carol, ["duel-b"]);
        server.ActivateParticipation(carol, carolV1.VersionId);
        server.StopParticipation(bob);

        var battle2 = server.RunMatchmaking().Combat!;
        Assert.Equal("duel-b", battle2.RuleSetId);
        Assert.Equal(aliceV2.VersionId, battle2.Player1VersionId);

        var pinnedBattle1 = server.GetBattle(battle1.MatchId);
        Assert.Equal(("duel-a", aliceV1.VersionId, bobV1.VersionId),
            (pinnedBattle1.RuleSetId, pinnedBattle1.Player1VersionId, pinnedBattle1.Player2VersionId));
        Assert.Equal(2, server.GetPlayerBattles(alice.PlayerId).Count);
        Assert.Single(server.GetPlayerBattles(bob.PlayerId));

        server.StopParticipation(alice);
        server.StopParticipation(carol);
        Assert.Equal(MatchmakingKind.NoMatch, server.RunMatchmaking().Kind);

        server.StartCombat(battle1.MatchId);
        server.StartCombat(battle2.MatchId);

        var turnBattle2 = server.ExecuteCombatTurn(battle2.MatchId);
        Assert.Equal(CombatStatus.InProgress, turnBattle2.Status);
        Assert.Equal(MatchState.Running, server.GetBattle(battle1.MatchId).State);

        var battle1Result = server.RunBattleToCompletion(battle1.MatchId);
        Assert.Equal((CombatStatus.Won, alice.PlayerId), (battle1Result.Outcome, battle1Result.WinnerPlayerId));
        Assert.Equal(MatchState.Running, server.GetBattle(battle2.MatchId).State);
    }

    [Fact]
    public void CancelsPendingProposalWhenParticipantStopsParticipation()
    {
        var server = new GameServer();
        server.RegisterRuleSet(CreateDuelRule("gap", allowDecline: true, maxGap: 0.5));

        var strong = server.Login(server.RegisterPlayer("strong", "pw", 1200).Login, "pw");
        var weak = server.Login(server.RegisterPlayer("weak", "pw", 400).Login, "pw");
        server.UploadProgram(strong, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.UploadProgram(weak, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);

        server.SelectRules(strong, ["gap"]);
        server.SelectRules(weak, ["gap"]);
        server.ActivateParticipation(strong);
        server.ActivateParticipation(weak);

        var proposal = server.RunMatchmaking().Proposal!;
        server.StopParticipation(weak);

        Assert.Equal(ProposalStatus.Cancelled, server.GetProposal(proposal.ProposalId).Status);
        Assert.Throws<InvalidOperationException>(() => server.AcceptProposal(strong, proposal.ProposalId));
        Assert.Throws<InvalidOperationException>(() => server.DeclineProposal(strong, proposal.ProposalId));
    }

    [Fact]
    public void RejectsInvalidServerOperationsAndAuthAttempts()
    {
        var server = new GameServer();
        Assert.Throws<ArgumentNullException>(() => server.RegisterRuleSet(null!));
        Assert.Throws<ArgumentException>(() => server.RegisterRuleSet(CreateDuelRule(" ")));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.RegisterRuleSet(CreateDuelRule("bad-low", true, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.RegisterRuleSet(CreateDuelRule("bad-high", true, 1.5)));
        server.RegisterRuleSet(CreateDuelRule("standard", allowDecline: true, maxGap: 0.5));

        Assert.Throws<ArgumentException>(() => server.RegisterPlayer("", "pw"));
        Assert.Throws<ArgumentException>(() => server.RegisterPlayer("u1", " "));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.RegisterPlayer("u1", "pw", -1));

        var p1 = server.RegisterPlayer("u1", "pw", 1000);
        var p2 = server.RegisterPlayer("u2", "pw", 400);
        var p3 = server.RegisterPlayer("u3", "pw", 1000);
        Assert.Throws<InvalidOperationException>(() => server.RegisterPlayer("U1", "pw"));
        Assert.Throws<UnauthorizedAccessException>(() => server.Login("missing", "pw"));
        Assert.Throws<UnauthorizedAccessException>(() => server.Login("u1", "wrong"));

        var s1 = server.Login("u1", "pw");
        var s2 = server.Login("u2", "pw");
        var s3 = server.Login("u3", "pw");
        var fakeSession = new LoginSession(Guid.NewGuid(), p1.PlayerId, "u1");
        var mismatchedSession = new LoginSession(s1.Token, p2.PlayerId, "u2");
        Assert.Throws<UnauthorizedAccessException>(() => server.SelectRules(fakeSession, ["standard"]));
        Assert.Throws<UnauthorizedAccessException>(() => server.SelectRules(mismatchedSession, ["standard"]));

        Assert.Throws<ArgumentException>(() => server.SelectRules(s1, []));
        Assert.Throws<ArgumentException>(() => server.SelectRules(s1, ["unknown"]));
        Assert.Throws<InvalidOperationException>(() => server.ActivateParticipation(s1));

        server.SelectRules(s1, ["standard"]);
        Assert.Throws<InvalidOperationException>(() => server.ActivateParticipation(s1));

        var rejected = server.UploadProgram(s1, "Ruby", "");
        var v1 = server.UploadProgram(s1, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        var v2 = server.UploadProgram(s2, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.UploadProgram(s3, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);

        Assert.Throws<InvalidOperationException>(() => server.ActivateParticipation(s1, 999));
        Assert.Throws<InvalidOperationException>(() => server.ActivateParticipation(s1, v2.VersionId));
        Assert.Throws<InvalidOperationException>(() => server.ActivateParticipation(s1, rejected.VersionId));

        server.ActivateParticipation(s1, v1.VersionId);
        server.SelectRules(s2, ["standard"]);
        server.ActivateParticipation(s2, v2.VersionId);

        var proposal = server.RunMatchmaking().Proposal!;
        Assert.Throws<InvalidOperationException>(() => server.AcceptProposal(s3, proposal.ProposalId));
        Assert.Throws<InvalidOperationException>(() => server.DeclineProposal(s3, proposal.ProposalId));

        server.AcceptProposal(s1, proposal.ProposalId);
        var match = server.AcceptProposal(s2, proposal.ProposalId).Combat!;

        Assert.Throws<ArgumentNullException>(() => server.SubscribeToBattle(match.MatchId, null!));
        Assert.Throws<InvalidOperationException>(() => server.SubscribeToBattle(match.MatchId, new NoopObserver()));
        Assert.Throws<InvalidOperationException>(() => server.ExecuteCombatTurn(match.MatchId));
        Assert.Throws<InvalidOperationException>(() => server.CompleteBattle(match.MatchId));

        server.StartCombat(match.MatchId);
        Assert.Throws<InvalidOperationException>(() => server.StartCombat(match.MatchId));
        Assert.Throws<ArgumentOutOfRangeException>(() => server.RunBattleToCompletion(match.MatchId, 0));
        Assert.Throws<InvalidOperationException>(() => server.RunBattleToCompletion(match.MatchId, 1));
    }

    [Fact]
    public void PrefersUndecidedPairAmongThreePlayersAfterDeclineAndSupportsFallbackReproposal()
    {
        var server = new GameServer();
        server.RegisterRuleSet(CreateDuelRule("gap", allowDecline: true, maxGap: 0.5));

        var veteran = server.Login(server.RegisterPlayer("veteran", "pw", 1000).Login, "pw");
        var rookie1 = server.Login(server.RegisterPlayer("rookie1", "pw", 500).Login, "pw");
        var rookie2 = server.Login(server.RegisterPlayer("rookie2", "pw", 400).Login, "pw");

        foreach (var session in new[] { veteran, rookie1, rookie2 })
        {
            server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
            server.SelectRules(session, ["gap"]);
            server.ActivateParticipation(session);
        }

        var first = server.RunMatchmaking();
        Assert.Equal(MatchmakingKind.Assigned, first.Kind);
        Assert.Equal((rookie1.PlayerId, rookie2.PlayerId), (first.Combat!.Player1Id, first.Combat.Player2Id));

        server.StopParticipation(rookie2);
        var proposal1 = server.RunMatchmaking().Proposal!;
        Assert.Equal((veteran.PlayerId, rookie1.PlayerId), (proposal1.Player1Id, proposal1.Player2Id));
        server.DeclineProposal(veteran, proposal1.ProposalId);

        var rookie3 = server.Login(server.RegisterPlayer("rookie3", "pw", 350).Login, "pw");
        server.UploadProgram(rookie3, RoslynProgramRunner.DefaultLanguage, ValidRotateProgram);
        server.SelectRules(rookie3, ["gap"]);
        server.ActivateParticipation(rookie3);

        var second = server.RunMatchmaking();
        Assert.NotEqual((veteran.PlayerId, rookie1.PlayerId),
            second.Kind == MatchmakingKind.Proposed
                ? (second.Proposal!.Player1Id, second.Proposal.Player2Id)
                : (second.Combat!.Player1Id, second.Combat.Player2Id));

        server.StopParticipation(rookie3);
        server.ActivateParticipation(rookie1);
        var reoffered = server.RunMatchmaking().Proposal!;
        Assert.Equal((veteran.PlayerId, rookie1.PlayerId), (reoffered.Player1Id, reoffered.Player2Id));
        server.DeclineProposal(veteran, reoffered.ProposalId);
        server.StopParticipation(veteran);
    }

    [Fact]
    public void HandlesProgramCrashAndNullOrdersDuringBattleAndDisposesFirstSessionOnLaunchFailure()
    {
        const string crashOnStep1 = """
            using System;
            using System.Collections.Generic;
            using System.Linq;
            using SpaceBattle2026.Core;

            public sealed class CrashLaterAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
                {
                    if (snapshot.Step == 1)
                        throw new InvalidOperationException("turn crash");

                    var ship = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                    return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                }
            }
            """;

        const string nullOnStep1 = """
            using System.Collections.Generic;
            using System.Linq;
            using SpaceBattle2026.Core;

            public sealed class NullLaterAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
                {
                    if (snapshot.Step == 1)
                        return null!;

                    var ship = snapshot.Vessels.First(s => s.PlayerId == playerId && s.IsActive);
                    return [CombatOrder.RotateClockwise(playerId, ship.VesselId)];
                }
            }
            """;

        var server = new GameServer();
        server.RegisterRuleSet(CreateDuelRule("duel"));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw", 1000).Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw", 1000).Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, crashOnStep1);
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, nullOnStep1);
        server.SelectRules(p1, ["duel"]);
        server.SelectRules(p2, ["duel"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);

        var match = server.RunMatchmaking().Combat!;
        server.StartCombat(match.MatchId);
        server.ExecuteCombatTurn(match.MatchId);
        var resilientTurn = server.ExecuteCombatTurn(match.MatchId);
        Assert.Equal(2, resilientTurn.Step);
        Assert.Equal(CombatStatus.InProgress, resilientTurn.Status);

        var failingRuntime = new FlakyRuntime();
        var flakyServer = new GameServer(failingRuntime);
        flakyServer.RegisterRuleSet(CreateDuelRule("duel"));
        var a = flakyServer.Login(flakyServer.RegisterPlayer("a", "pw", 1000).Login, "pw");
        var b = flakyServer.Login(flakyServer.RegisterPlayer("b", "pw", 1000).Login, "pw");
        flakyServer.UploadProgram(a, "C#/.NET", "first");
        flakyServer.UploadProgram(b, "C#/.NET", "second");
        flakyServer.SelectRules(a, ["duel"]);
        flakyServer.SelectRules(b, ["duel"]);
        flakyServer.ActivateParticipation(a);
        flakyServer.ActivateParticipation(b);

        var firstBattle = flakyServer.RunMatchmaking().Combat!;
        failingRuntime.FailOnSource = "first";
        Assert.Throws<InvalidOperationException>(() => flakyServer.StartCombat(firstBattle.MatchId));

        failingRuntime.FailOnSource = "second";
        failingRuntime.DisposedCount = 0;
        Assert.Throws<InvalidOperationException>(() => flakyServer.StartCombat(firstBattle.MatchId));
        Assert.Equal(1, failingRuntime.DisposedCount);
    }

    private sealed class FlakyRuntime : IProgramRunner
    {
        public string? FailOnSource { get; set; }
        public int DisposedCount { get; set; }
        public IReadOnlySet<string> SupportedLanguages { get; } = new HashSet<string>(["C#/.NET"]);

        public ProgramRunResult Launch(string language, string sourceCode)
        {
            if (sourceCode == FailOnSource)
                return ProgramRunResult.Failure(["Simulated launch failure."]);

            return ProgramRunResult.Success(new StubSession(() => DisposedCount++));
        }

        private sealed class StubSession(Action onDispose) : IPlayerProgramHandle
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                [CombatOrder.Move(playerId, 10)];
            public void Dispose() => onDispose();
        }
    }

    private sealed class NoopObserver : ISpectator
    {
        public void OnUpdate(SpectateUpdate update)
        {
        }
    }
}
