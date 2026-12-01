using Goryujin.Api.Domain;
using Goryujin.Api.Security;

Expect(LeagueCalculator.Calculate(1000) == "赤竜", "Rating 1000 should be Red Dragon.");
Expect(LeagueCalculator.Calculate(1049) == "赤竜", "Rating 1049 should be Red Dragon.");
Expect(LeagueCalculator.Calculate(1050) == "黒竜", "Rating 1050 should be Black Dragon.");
Expect(LeagueCalculator.Calculate(1099) == "黒竜", "Rating 1099 should be Black Dragon.");
Expect(LeagueCalculator.Calculate(1100) == "青竜", "Rating 1100 should be Blue Dragon.");
Expect(LeagueCalculator.Calculate(1149) == "青竜", "Rating 1149 should be Blue Dragon.");
Expect(LeagueCalculator.Calculate(1150) == "白竜", "Rating 1150 should be White Dragon.");
Expect(LeagueCalculator.Calculate(1199) == "白竜", "Rating 1199 should be White Dragon.");
Expect(LeagueCalculator.Calculate(1200) == "黄竜", "Rating 1200 should be Yellow Dragon.");

RatingChange equalWinner = RatingCalculator.Calculate(
    1000, 1000, MatchOutcome.Win);
Expect(equalWinner.RatingAfter == 1016, "Equal-rating winner should gain 16.");
Expect(equalWinner.ActualChange == 16, "Winner actual change should be 16.");
Expect(!equalWinner.WasClamped, "Winner should not be clamped.");

RatingChange equalLoser = RatingCalculator.Calculate(
    1000, 1000, MatchOutcome.Loss);
Expect(equalLoser.CalculatedChange == -16, "Equal-rating loser should calculate -16.");
Expect(equalLoser.RatingAfter == 1000, "Rating must not fall below 1000.");
Expect(equalLoser.ActualChange == 0, "Clamped actual change should be zero.");
Expect(equalLoser.WasClamped, "Minimum-rating loss should be marked clamped.");

RatingChange upsetWinner = RatingCalculator.Calculate(
    1000, 1400, MatchOutcome.Win);
RatingChange upsetLoser = RatingCalculator.Calculate(
    1400, 1000, MatchOutcome.Loss);
Expect(upsetWinner.ActualChange > 16, "An upset winner should gain more than 16.");
Expect(upsetLoser.ActualChange < -16, "An upset loser should lose more than 16.");

(byte[] salt, byte[] hash, int iterations) = PinHasher.Hash("1234");
Expect(PinHasher.Verify("1234", salt, hash, iterations), "Correct PIN should verify.");
Expect(!PinHasher.Verify("4321", salt, hash, iterations), "Wrong PIN must fail.");

string token1 = AccessTokens.Create();
string token2 = AccessTokens.Create();
Expect(token1.Length == 64, "Access token must contain 64 hex characters.");
Expect(token1 != token2, "Access tokens must be unique.");
Expect(
    AccessTokens.Hash(token1).SequenceEqual(AccessTokens.Hash(token1)),
    "Token hashing must be deterministic.");

Console.WriteLine("All backend smoke tests passed.");

static void Expect(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}
