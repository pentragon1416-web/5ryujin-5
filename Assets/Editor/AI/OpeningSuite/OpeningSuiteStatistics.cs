using System;
using System.Collections.Generic;
using System.Linq;
using Goryujin.GameCore;

namespace Goryujin.AI.OpeningSuite
{
    [Serializable]
    public sealed class OpeningEvaluationSummary
    {
        public int openingCount;
        public int gameCount;
        public int completedGames;
        public int abnormalGames;
        public int newWins;
        public int newLosses;
        public int draws;
        public double newScoreRate;
        public int newPlayer1Wins;
        public int newPlayer1Losses;
        public int newPlayer2Wins;
        public int newPlayer2Losses;
        public int newSweepPairs;
        public int splitPairs;
        public int oldSweepPairs;
        public double pairMeanScore;
        public double randomizationOneSidedP;
        public double bootstrap95Low;
        public double bootstrap95High;
        public OpeningPairResult[] pairs;
    }

    [Serializable]
    public sealed class OpeningPairResult
    {
        public string openingId;
        public int plyCount;
        public bool currentPlayer;
        public double newPoints;
        public double pairScore;
        public string firstGameWinner;
        public string secondGameWinner;
        public bool valid;
    }

    public sealed class OpeningEvaluationGame
    {
        public OpeningSuiteEntry Opening { get; }
        public bool NewModelIsPlayer1 { get; }
        public SelfPlayMatchRecord Match { get; }
        public double ElapsedSeconds { get; }

        public OpeningEvaluationGame(
            OpeningSuiteEntry opening,
            bool newModelIsPlayer1,
            SelfPlayMatchRecord match,
            double elapsedSeconds)
        {
            Opening = opening;
            NewModelIsPlayer1 = newModelIsPlayer1;
            Match = match;
            ElapsedSeconds = elapsedSeconds;
        }
    }

    public static class OpeningSuiteStatistics
    {
        public static OpeningEvaluationSummary Build(
            IReadOnlyList<OpeningEvaluationGame> games,
            string newAgentId,
            int bootstrapSeed = 20261125,
            int bootstrapSamples = 10000)
        {
            if (games == null) throw new ArgumentNullException(nameof(games));
            if ((games.Count & 1) != 0) throw new ArgumentException("対局数は偶数である必要があります。", nameof(games));
            var pairs = new List<OpeningPairResult>();
            int newWins = 0;
            int newLosses = 0;
            int draws = 0;
            int abnormal = 0;
            int newP1Wins = 0;
            int newP1Losses = 0;
            int newP2Wins = 0;
            int newP2Losses = 0;

            foreach (IGrouping<string, OpeningEvaluationGame> group in games.GroupBy(game => game.Opening.openingId))
            {
                List<OpeningEvaluationGame> pairGames = group.OrderByDescending(game => game.NewModelIsPlayer1).ToList();
                if (pairGames.Count != 2
                    || pairGames[0].NewModelIsPlayer1 == pairGames[1].NewModelIsPlayer1)
                {
                    throw new InvalidOperationException(group.Key + ": 陣営交換2局になっていません。");
                }

                double points = 0d;
                bool valid = true;
                var winners = new string[2];
                for (int index = 0; index < pairGames.Count; index++)
                {
                    OpeningEvaluationGame game = pairGames[index];
                    SelfPlayMatchRecord match = game.Match;
                    if (!match.IsValid)
                    {
                        abnormal++;
                        valid = false;
                        winners[index] = "abnormal";
                        continue;
                    }
                    if (!match.Winner.HasValue)
                    {
                        draws++;
                        points += 0.5d;
                        winners[index] = "draw";
                        continue;
                    }

                    bool newPlayerSeat = game.NewModelIsPlayer1 ? false : true;
                    bool newWon = match.Winner.Value == newPlayerSeat;
                    winners[index] = newWon ? "new" : "old";
                    if (newWon)
                    {
                        newWins++;
                        points += 1d;
                        if (game.NewModelIsPlayer1) newP1Wins++; else newP2Wins++;
                    }
                    else
                    {
                        newLosses++;
                        if (game.NewModelIsPlayer1) newP1Losses++; else newP2Losses++;
                    }
                }

                OpeningSuiteEntry opening = pairGames[0].Opening;
                pairs.Add(new OpeningPairResult
                {
                    openingId = opening.openingId,
                    plyCount = opening.plyCount,
                    currentPlayer = opening.expectedCurrentPlayer,
                    newPoints = points,
                    pairScore = points / 2d,
                    firstGameWinner = winners[0],
                    secondGameWinner = winners[1],
                    valid = valid,
                });
            }

            List<double> validScores = pairs.Where(pair => pair.valid).Select(pair => pair.pairScore).ToList();
            double mean = validScores.Count == 0 ? 0d : validScores.Average();
            (double low, double high) = BootstrapInterval(validScores, bootstrapSeed, bootstrapSamples);
            return new OpeningEvaluationSummary
            {
                openingCount = pairs.Count,
                gameCount = games.Count,
                completedGames = games.Count - abnormal,
                abnormalGames = abnormal,
                newWins = newWins,
                newLosses = newLosses,
                draws = draws,
                newScoreRate = (newWins + (draws * 0.5d)) / Math.Max(1d, games.Count - abnormal),
                newPlayer1Wins = newP1Wins,
                newPlayer1Losses = newP1Losses,
                newPlayer2Wins = newP2Wins,
                newPlayer2Losses = newP2Losses,
                newSweepPairs = pairs.Count(pair => pair.valid && pair.newPoints == 2d),
                splitPairs = pairs.Count(pair => pair.valid && pair.newPoints == 1d),
                oldSweepPairs = pairs.Count(pair => pair.valid && pair.newPoints == 0d),
                pairMeanScore = mean,
                randomizationOneSidedP = ExactRandomizationOneSidedP(validScores),
                bootstrap95Low = low,
                bootstrap95High = high,
                pairs = pairs.OrderBy(pair => pair.openingId, StringComparer.Ordinal).ToArray(),
            };
        }

        public static double ExactRandomizationOneSidedP(IReadOnlyList<double> pairScores)
        {
            if (pairScores == null || pairScores.Count == 0) return 1d;
            var effects = pairScores
                .Select(score => (int)Math.Round((score - 0.5d) * 4d))
                .Where(effect => effect != 0)
                .ToList();
            if (effects.Count == 0) return 1d;
            int observed = effects.Sum();
            var distribution = new Dictionary<int, long> { [0] = 1L };
            foreach (int effect in effects)
            {
                var next = new Dictionary<int, long>();
                foreach (KeyValuePair<int, long> item in distribution)
                {
                    Add(next, item.Key + Math.Abs(effect), item.Value);
                    Add(next, item.Key - Math.Abs(effect), item.Value);
                }
                distribution = next;
            }
            long extreme = distribution.Where(item => item.Key >= observed).Sum(item => item.Value);
            long total = distribution.Sum(item => item.Value);
            return extreme / (double)total;
        }

        private static (double low, double high) BootstrapInterval(
            IReadOnlyList<double> scores,
            int seed,
            int samples)
        {
            if (scores == null || scores.Count == 0 || samples <= 0) return (0d, 1d);
            var random = new DeterministicRandom(seed);
            var means = new double[samples];
            for (int sample = 0; sample < samples; sample++)
            {
                double sum = 0d;
                for (int i = 0; i < scores.Count; i++) sum += scores[random.Next(scores.Count)];
                means[sample] = sum / scores.Count;
            }
            Array.Sort(means);
            int lowIndex = Math.Max(0, (int)Math.Floor(samples * 0.025d));
            int highIndex = Math.Min(samples - 1, (int)Math.Ceiling(samples * 0.975d) - 1);
            return (means[lowIndex], means[highIndex]);
        }

        private static void Add(IDictionary<int, long> target, int key, long value)
        {
            target.TryGetValue(key, out long current);
            target[key] = checked(current + value);
        }
    }
}
