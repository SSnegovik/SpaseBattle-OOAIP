namespace SpaceBattle2026.Core;

public static class RatingDefaults
{
    public const int InitialRating = 1000;
    public const int MinimumRating = 0;
}

public interface IRatingFormula
{
    (int Player1Rating, int Player2Rating) Calculate(
        int player1Rating,
        int player2Rating,
        CombatStatus outcome,
        int? winnerPlayerId,
        int player1Id);
}

public sealed class ArenaRating : IRatingFormula
{
    private const int Scale = 30;
    private const int WinBonus = 6;
    private const double Spread = 500d;

    public (int Player1Rating, int Player2Rating) Calculate(
        int player1Rating,
        int player2Rating,
        CombatStatus outcome,
        int? winnerPlayerId,
        int player1Id)
    {
        var actual = ResolveScore(outcome, winnerPlayerId, player1Id);
        var expected = ExpectedScore(player1Rating, player2Rating);
        var shift = (int)Math.Round(Scale * (actual - expected) + WinBonus * (actual - 0.5));

        return (Math.Max(RatingDefaults.MinimumRating, player1Rating + shift), Math.Max(RatingDefaults.MinimumRating, player2Rating - shift));
    }

    private static double ResolveScore(CombatStatus outcome, int? winnerPlayerId, int player1Id)
    {
        if (outcome == CombatStatus.Draw)
            return 0.5;

        return winnerPlayerId == player1Id ? 1.0 : 0.0;
    }

    private static double ExpectedScore(int player1Rating, int player2Rating)
    {
        var exponent = (player2Rating - player1Rating) / Spread;
        return 1.0 / (1.0 + Math.Pow(10.0, exponent));
    }
}

public interface IGapPolicy
{
    bool RequiresProposal(RuleSet ruleSet, int firstRating, int secondRating);
}

public sealed class ProportionalGapPolicy : IGapPolicy
{
    public bool RequiresProposal(RuleSet ruleSet, int firstRating, int secondRating)
    {
        if (!ruleSet.AllowDeclineOnRatingGap)
            return false;

        var largest = Math.Max(firstRating, secondRating);
        if (largest <= 0)
            return false;

        var smallest = Math.Min(firstRating, secondRating);
        return largest - smallest >= ruleSet.MaxRatingGapRatio * largest;
    }
}
