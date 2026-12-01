namespace Goryujin.Api.Domain;

public enum MatchOutcome
{
    Loss = 0,
    Win = 1
}

public sealed record RatingChange(
    int RatingBefore,
    int RatingAfter,
    int CalculatedChange)
{
    public int ActualChange => RatingAfter - RatingBefore;
    public bool WasClamped => CalculatedChange != ActualChange;
}

public static class RatingCalculator
{
    public const int InitialRating = 1000;
    public const int MinimumRating = 1000;
    public const int DefaultKFactor = 32;

    public static RatingChange Calculate(
        int ownRating,
        int opponentRating,
        MatchOutcome outcome,
        int kFactor = DefaultKFactor)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(
            ownRating,
            MinimumRating);
        ArgumentOutOfRangeException.ThrowIfLessThan(
            opponentRating,
            MinimumRating);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(kFactor, 0);

        double score = outcome == MatchOutcome.Win ? 1.0 : 0.0;
        double expectedScore = 1.0 /
            (1.0 + Math.Pow(
                10.0,
                ((double)opponentRating - ownRating) / 400.0));

        int calculatedChange = (int)Math.Round(
            kFactor * (score - expectedScore),
            MidpointRounding.AwayFromZero);
        int ratingAfter = Math.Max(
            MinimumRating,
            ownRating + calculatedChange);

        return new RatingChange(
            ownRating,
            ratingAfter,
            calculatedChange);
    }
}
