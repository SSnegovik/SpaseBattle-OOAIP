using SpaceBattle2026.Core;

namespace SpaceBattle2026.Tests;

public class ReviewServerFixesTests
{
    [Fact]
    public void RejectsProgramsReturningNoOrdersDuringAdmissionProbe()
    {
        var server = new GameServer();
        var session = server.Login(server.RegisterPlayer("empty", "pw").Login, "pw");

        var version = server.UploadProgram(session, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;

            public sealed class EmptyAgent : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) => [];
            }
            """);

        Assert.Equal(ProgramStatus.Rejected, version.Status);
        Assert.Contains("empty", version.RejectionReasons[0]);
    }

    [Fact]
    public void RejectsOrderClaimedOnBehalfOfAnotherSessionPlayer()
    {
        var server = new GameServer();
        server.RegisterRuleSet(MatchmakingAndServerTests.CreateDuelRule("duel"));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw").Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw").Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidMoveProgram);
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, """
            using System.Collections.Generic;
            using SpaceBattle2026.Core;

            public sealed class Impersonator : IPlayerProgram
            {
                public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                    [CombatOrder.Move(1, 10)];
            }
            """);
        server.SelectRules(p1, ["duel"]);
        server.SelectRules(p2, ["duel"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);

        var match = server.RunMatchmaking().Combat!;
        server.StartCombat(match.MatchId);

        var observer = new ObservationAndRatingTests.RecordingObserver();
        using var subscription = server.SubscribeToBattle(match.MatchId, observer);
        server.ExecuteCombatTurn(match.MatchId);

        var snapshot = Assert.Single(observer.Updates).Snapshot;
        Assert.Equal(new IntVector(2, 2), snapshot.Vessels.Single(v => v.VesselId == 10).Position);
        Assert.Equal(new IntVector(3, 2), snapshot.Vessels.Single(v => v.VesselId == 20).Position);
    }

    [Fact]
    public void SnapshotsMutableSettingsCollectionsWhenBattleIsAssigned()
    {
        var seeds = new List<VesselSeed>();
        var ruleConfigs = new Dictionary<string, string> { ["Unused"] = "[]" };
        var strategies = new Dictionary<string, Func<IReadOnlyList<Vessel>, ICommand>>
        {
            ["Custom"] = _ => new ActionCommand(() => { })
        };

        var rule = new RuleSet(
            "mutable",
            "Mutable",
            (p1, p2) =>
            {
                seeds.Clear();
                seeds.Add(new VesselSeed(10, p1, new(1, 2), 0d, 5, 2));
                seeds.Add(new VesselSeed(20, p2, new(3, 2), Math.PI, 5, 2));
                return new CombatSettings
                {
                    Width = 6,
                    Height = 6,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MissileAmmoCost = 1,
                    InitialVessels = seeds,
                    RuleConfigs = ruleConfigs,
                    CollisionStrategies = strategies
                };
            });

        var server = new GameServer();
        server.RegisterRuleSet(rule);

        var p1 = server.Login(server.RegisterPlayer("p1", "pw").Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw").Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.SelectRules(p1, ["mutable"]);
        server.SelectRules(p2, ["mutable"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);

        var match = server.RunMatchmaking().Combat!;
        seeds.Clear();
        ruleConfigs.Clear();
        strategies.Clear();

        var snapshot = server.StartCombat(match.MatchId);
        Assert.Equal(2, snapshot.Vessels.Count);
    }

    [Fact]
    public void KeepsProposalPendingWhenBattleAssignmentFailsAndAllowsRetry()
    {
        var attempts = 0;
        var rule = new RuleSet(
            "gap",
            "Gap",
            (p1, p2) =>
            {
                attempts++;
                if (attempts == 1)
                    throw new InvalidOperationException("factory failure");

                return new CombatSettings
                {
                    Width = 6,
                    Height = 6,
                    VesselSpeed = 1,
                    MissileSpeed = 2,
                    MissileAmmoCost = 1,
                    InitialVessels =
                    [
                        new VesselSeed(10, p1, new(1, 2), 0d, 5, 2),
                        new VesselSeed(20, p2, new(3, 2), Math.PI, 5, 2)
                    ]
                };
            },
            AllowDeclineOnRatingGap: true,
            MaxRatingGapRatio: 0.5);

        var server = new GameServer();
        server.RegisterRuleSet(rule);

        var veteran = server.Login(server.RegisterPlayer("veteran", "pw", 1000).Login, "pw");
        var rookie = server.Login(server.RegisterPlayer("rookie", "pw", 500).Login, "pw");
        server.UploadProgram(veteran, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.UploadProgram(rookie, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.SelectRules(veteran, ["gap"]);
        server.SelectRules(rookie, ["gap"]);
        server.ActivateParticipation(veteran);
        server.ActivateParticipation(rookie);

        var proposal = server.RunMatchmaking().Proposal!;
        server.AcceptProposal(veteran, proposal.ProposalId);
        Assert.Throws<InvalidOperationException>(() => server.AcceptProposal(rookie, proposal.ProposalId));

        Assert.Equal(ProposalStatus.Pending, server.GetProposal(proposal.ProposalId).Status);
        Assert.Empty(server.GetPlayerBattles(veteran.PlayerId));
        Assert.Empty(server.GetPlayerBattles(rookie.PlayerId));

        var retried = server.AcceptProposal(rookie, proposal.ProposalId);
        Assert.NotNull(retried.Combat);
        Assert.Equal(ProposalStatus.Accepted, retried.Proposal.Status);
        Assert.Single(server.GetPlayerBattles(veteran.PlayerId));
        Assert.Single(server.GetPlayerBattles(rookie.PlayerId));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void DoesNotLaunchProgramsWhenPinnedConfigurationIsInvalid()
    {
        var runtime = new CountingRuntime();
        var server = new GameServer(runtime);
        server.RegisterRuleSet(new RuleSet(
            "broken",
            "Broken",
            (p1, p2) => new CombatSettings
            {
                Width = 0,
                Height = 5,
                VesselSpeed = 1,
                MissileSpeed = 2,
                MissileAmmoCost = 1,
                InitialVessels =
                [
                    new VesselSeed(10, p1, new(0, 0), 0d, 5, 2),
                    new VesselSeed(20, p2, new(2, 0), Math.PI, 5, 2)
                ]
            }));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw").Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw").Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, "first");
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, "second");
        server.SelectRules(p1, ["broken"]);
        server.SelectRules(p2, ["broken"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);

        var match = server.RunMatchmaking().Combat!;
        runtime.Launches = 0;
        runtime.Disposed = 0;

        Assert.Throws<ArgumentOutOfRangeException>(() => server.StartCombat(match.MatchId));
        Assert.Equal(0, runtime.Launches);
        Assert.Equal(0, runtime.Disposed);
        Assert.Equal(MatchState.Assigned, server.GetBattle(match.MatchId).State);
    }

    [Fact]
    public void DoesNotNotifyObserverDisposedDuringDelivery()
    {
        var server = new GameServer();
        server.RegisterRuleSet(MatchmakingAndServerTests.CreateDuelRule("duel"));
        var p1 = server.Login(server.RegisterPlayer("p1", "pw").Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw").Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, MatchmakingAndServerTests.ValidRotateProgram);
        server.SelectRules(p1, ["duel"]);
        server.SelectRules(p2, ["duel"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);
        var match = server.RunMatchmaking().Combat!;
        server.StartCombat(match.MatchId);

        var second = new ObservationAndRatingTests.RecordingObserver();
        SpectateSubscription? secondSubscription = null;
        var first = new ActionObserver(_ => secondSubscription!.Dispose());
        using var firstSubscription = server.SubscribeToBattle(match.MatchId, first);
        secondSubscription = server.SubscribeToBattle(match.MatchId, second);

        server.ExecuteCombatTurn(match.MatchId);
        Assert.Empty(second.Updates);
        Assert.Single(first.Updates);

        server.ExecuteCombatTurn(match.MatchId);
        Assert.Empty(second.Updates);
        Assert.Equal(2, first.Updates.Count);
    }

    [Fact]
    public void FixesResultEvenWhenObserverThrowsOnFinalTurn()
    {
        var runtime = new ScriptedRuntime();
        var server = new GameServer(runtime);
        server.RegisterRuleSet(new RuleSet(
            "duel",
            "Duel",
            (p1, p2) => new CombatSettings
            {
                Width = 4,
                Height = 1,
                VesselSpeed = 1,
                MissileSpeed = 2,
                MissileAmmoCost = 1,
                InitialVessels =
                [
                    new VesselSeed(10, p1, new(0, 0), 0d, 5, 2),
                    new VesselSeed(20, p2, new(2, 0), Math.PI, 5, 2)
                ]
            }));

        var p1 = server.Login(server.RegisterPlayer("p1", "pw").Login, "pw");
        var p2 = server.Login(server.RegisterPlayer("p2", "pw").Login, "pw");
        server.UploadProgram(p1, RoslynProgramRunner.DefaultLanguage, "shooter");
        server.UploadProgram(p2, RoslynProgramRunner.DefaultLanguage, "idle");
        server.SelectRules(p1, ["duel"]);
        server.SelectRules(p2, ["duel"]);
        server.ActivateParticipation(p1);
        server.ActivateParticipation(p2);
        var match = server.RunMatchmaking().Combat!;
        server.StartCombat(match.MatchId);

        var failing = new ThrowingObserver();
        var normal = new ObservationAndRatingTests.RecordingObserver();
        using var failingSubscription = server.SubscribeToBattle(match.MatchId, failing);
        using var normalSubscription = server.SubscribeToBattle(match.MatchId, normal);

        var result = server.ExecuteCombatTurn(match.MatchId);
        Assert.Equal(1, result.Step);
        Assert.Equal(CombatStatus.Won, result.Status);

        var stored = server.GetBattleResult(match.MatchId);
        Assert.Equal(CombatStatus.Won, stored.Outcome);
        Assert.Single(normal.Updates);
        Assert.Equal((1018, 982), (server.GetPlayer(p1.PlayerId).Rating, server.GetPlayer(p2.PlayerId).Rating));

        server.CompleteBattle(match.MatchId);
        Assert.Equal((1018, 982), (server.GetPlayer(p1.PlayerId).Rating, server.GetPlayer(p2.PlayerId).Rating));
    }

    private sealed class ActionObserver(Action<SpectateUpdate> action) : ISpectator
    {
        public List<SpectateUpdate> Updates { get; } = [];

        public void OnUpdate(SpectateUpdate update)
        {
            Updates.Add(update);
            action(update);
        }
    }

    private sealed class ThrowingObserver : ISpectator
    {
        public void OnUpdate(SpectateUpdate update) => throw new InvalidOperationException("observer failure");
    }

    private sealed class CountingRuntime : IProgramRunner
    {
        public int Launches { get; set; }
        public int Disposed { get; set; }
        public IReadOnlySet<string> SupportedLanguages { get; } = new HashSet<string>(["C#/.NET"]);

        public ProgramRunResult Launch(string language, string sourceCode)
        {
            Launches++;
            return ProgramRunResult.Success(new Session(() => Disposed++));
        }

        private sealed class Session(Action onDispose) : IPlayerProgramHandle
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot) =>
                [CombatOrder.Move(playerId, 10)];

            public void Dispose() => onDispose();
        }
    }

    private sealed class ScriptedRuntime : IProgramRunner
    {
        public IReadOnlySet<string> SupportedLanguages { get; } = new HashSet<string>(["C#/.NET"]);

        public ProgramRunResult Launch(string language, string sourceCode) =>
            ProgramRunResult.Success(new Session(sourceCode));

        private sealed class Session(string source) : IPlayerProgramHandle
        {
            public IReadOnlyList<CombatOrder> DecideOrders(int playerId, CombatSnapshot snapshot)
            {
                if (source == "shooter")
                    return [playerId == 1 ? CombatOrder.Fire(1, 10) : CombatOrder.Move(playerId, 10)];

                return [playerId == 1 ? CombatOrder.Move(1, 10) : CombatOrder.RotateClockwise(2, 20)];
            }

            public void Dispose()
            {
            }
        }
    }
}
