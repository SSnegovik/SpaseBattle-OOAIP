namespace SpaceBattle2026.Core;

public sealed partial class GameServer
{
    public CombatSnapshot StartCombat(int matchId)
    {
        var host = matches[matchId];
        if (host.State != MatchState.Assigned)
            throw new InvalidOperationException("Combat has already been started.");

        var combat = new Combat(host.PinnedConfig);

        var first = programRunner.Launch(host.Player1Version.Language, host.Player1Version.SourceCode);
        if (!first.Succeeded)
            throw LaunchFailure(1, first.Errors);

        var second = programRunner.Launch(host.Player2Version.Language, host.Player2Version.SourceCode);
        if (!second.Succeeded)
        {
            first.Session!.Dispose();
            throw LaunchFailure(2, second.Errors);
        }

        host.Start(combat, first.Session!, second.Session!);
        return combat.GetSnapshot();
    }

    public SpectateSubscription SubscribeToBattle(int matchId, ISpectator observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        var host = matches[matchId];
        if (host.Combat is null)
            throw new InvalidOperationException("Combat must be started before observing.");

        var entry = new ObserverEntry(observer);
        host.Observers.Add(entry);
        return new SpectateSubscription(matchId, host.Combat.GetSnapshot(), () =>
        {
            entry.Active = false;
            host.Observers.Remove(entry);
        });
    }

    public StepResult ExecuteCombatTurn(int matchId)
    {
        var host = matches[matchId];
        if (host.State != MatchState.Running)
            throw new InvalidOperationException("Combat is not currently running.");

        var combat = host.Combat!;
        var eventCursor = combat.Events.Count;
        var view = combat.GetSnapshot();

        SubmitProgramOrders(host, combat, host.Player1Id, host.Player1Session!, view);
        SubmitProgramOrders(host, combat, host.Player2Id, host.Player2Session!, view);
        DrainOrderQueue(host, combat);

        var result = combat.AdvanceStep();

        if (combat.Status != CombatStatus.InProgress)
            CompleteBattle(matchId);

        NotifyObservers(host, eventCursor);
        return result;
    }

    public MatchResult RunBattleToCompletion(int matchId, int maxTurns = 100)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTurns);
        var host = matches[matchId];
        var turnsPlayed = 0;
        while (turnsPlayed < maxTurns && host.State == MatchState.Running)
        {
            ExecuteCombatTurn(matchId);
            turnsPlayed++;
        }

        return CompleteBattle(matchId);
    }

    public MatchResult CompleteBattle(int matchId)
    {
        if (outcomes.TryGetValue(matchId, out var known))
            return known;

        var host = matches[matchId];
        var combat = host.Combat;
        if (combat is null || combat.Status == CombatStatus.InProgress)
            throw new InvalidOperationException("Combat has not finished yet.");

        var statistics = CollectStatistics(host, combat);
        var first = accounts[host.Player1Id];
        var second = accounts[host.Player2Id];
        var firstBefore = first.Rating;
        var secondBefore = second.Rating;

        var (firstAfter, secondAfter) = ratingFormula.Calculate(
            firstBefore,
            secondBefore,
            combat.Status,
            combat.WinnerPlayerId,
            host.Player1Id);

        first.Rating = firstAfter;
        second.Rating = secondAfter;
        ApplyOutcomeCounters(first, second, host.Player1Id, combat.Status, combat.WinnerPlayerId);

        var record = new MatchResult(
            matchId,
            host.RuleSetId,
            host.Player1Id,
            host.Player1Version.VersionId,
            host.Player2Id,
            host.Player2Version.VersionId,
            combat.Status,
            combat.WinnerPlayerId,
            statistics,
            firstBefore,
            first.Rating,
            secondBefore,
            second.Rating);

        outcomes.Add(matchId, record);
        matchHistory.Add(record);
        host.Finish();
        return record;
    }

    public MatchResult GetBattleResult(int matchId) => outcomes[matchId];

    public IReadOnlyList<MatchResult> GetMatchHistory() => matchHistory.ToArray();

    public RankingRow GetPlayerStats(int playerId)
    {
        var player = accounts[playerId];
        return new RankingRow(player.PlayerId, player.Login, player.Rating, player.Wins, player.Losses, player.Draws);
    }

    public IReadOnlyList<RankingRow> GetLeaderboard() =>
        accounts.Values
            .OrderByDescending(player => player.Rating)
            .ThenByDescending(player => player.Wins)
            .ThenBy(player => player.PlayerId)
            .Select(player => new RankingRow(player.PlayerId, player.Login, player.Rating, player.Wins, player.Losses, player.Draws))
            .ToArray();

    private static InvalidOperationException LaunchFailure(int playerNumber, IReadOnlyList<string> errors) =>
        new($"Failed to start player {playerNumber} program: {string.Join("; ", errors)}");

    private static void DrainOrderQueue(BattleHost host, Combat combat)
    {
        for (var outcome = combat.ProcessNextCommand(); outcome is OrderOutcome current; outcome = combat.ProcessNextCommand())
        {
            if (current.Succeeded)
                host.ExecutedOrders++;
            else
                host.RejectedOrders++;
        }
    }

    private static MatchStatistics CollectStatistics(BattleHost host, Combat combat)
    {
        var snapshot = combat.GetSnapshot();
        return new MatchStatistics(
            snapshot.Step,
            host.ExecutedOrders,
            host.RejectedOrders,
            CountEvents(combat, CombatEventKind.RocketFired),
            CountEvents(combat, CombatEventKind.ShipDisabled),
            CountActive(snapshot, host.Player1Id),
            CountActive(snapshot, host.Player2Id));
    }

    private static int CountEvents(Combat combat, CombatEventKind kind)
    {
        var total = 0;
        foreach (var battleEvent in combat.Events)
        {
            if (battleEvent.Kind == kind)
                total++;
        }

        return total;
    }

    private static int CountActive(CombatSnapshot snapshot, int playerId)
    {
        var total = 0;
        foreach (var ship in snapshot.Vessels)
        {
            if (ship.PlayerId == playerId && ship.IsActive)
                total++;
        }

        return total;
    }

    private static void ApplyOutcomeCounters(
        PlayerRecord first,
        PlayerRecord second,
        int firstPlayerId,
        CombatStatus status,
        int? winnerPlayerId)
    {
        if (status == CombatStatus.Draw)
        {
            first.Draws++;
            second.Draws++;
            return;
        }

        if (winnerPlayerId == firstPlayerId)
        {
            first.Wins++;
            second.Losses++;
            return;
        }

        second.Wins++;
        first.Losses++;
    }
}
