using System;

public enum MatchOutcome
{
    Loss = 0,
    Win = 1
}

public readonly struct RatingChange
{
    public int RatingBefore { get; }
    public int RatingAfter { get; }
    public int CalculatedChange { get; }
    public int ActualChange => RatingAfter - RatingBefore;
    public bool WasClamped => CalculatedChange != ActualChange;

    public RatingChange(
        int ratingBefore,
        int ratingAfter,
        int calculatedChange)
    {
        RatingBefore = ratingBefore;
        RatingAfter = ratingAfter;
        CalculatedChange = calculatedChange;
    }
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
        if (ownRating < MinimumRating)
        {
            throw new ArgumentOutOfRangeException(
                nameof(ownRating),
                $"Rating must be at least {MinimumRating}.");
        }

        if (opponentRating < MinimumRating)
        {
            throw new ArgumentOutOfRangeException(
                nameof(opponentRating),
                $"Rating must be at least {MinimumRating}.");
        }

        if (kFactor <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(kFactor),
                "K-factor must be greater than zero.");
        }

        double score = GetScore(outcome);
        double expectedScore = 1.0 / (
            1.0 + Math.Pow(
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

    private static double GetScore(MatchOutcome outcome)
    {
        switch (outcome)
        {
            case MatchOutcome.Win:
                return 1.0;
            case MatchOutcome.Loss:
                return 0.0;
            default:
                throw new ArgumentOutOfRangeException(nameof(outcome));
        }
    }
}
