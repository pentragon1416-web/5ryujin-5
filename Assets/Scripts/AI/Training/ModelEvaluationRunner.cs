using System;

namespace Goryujin.AI
{
    /// <summary>
    /// 候補モデルと現在採用中のモデルを先後交代で対戦させ、採用可否を判定します。
    /// </summary>
    public sealed class ModelEvaluationRunner
    {
        public const string CandidateAgentId = "evaluation-candidate";
        public const string IncumbentAgentId = "evaluation-incumbent";
        public const int OpeningSamplingMoveCount = 8;

        private readonly SelfPlayRunner selfPlayRunner;

        public ModelEvaluationRunner(SelfPlayRunner selfPlayRunner = null)
        {
            this.selfPlayRunner = selfPlayRunner ?? new SelfPlayRunner();
        }

        public ModelEvaluationResult Evaluate(
            IPolicyValueEvaluator candidate,
            IPolicyValueEvaluator incumbent,
            ModelEvaluationSettings settings)
        {
            if (candidate == null) throw new ArgumentNullException(nameof(candidate));
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            SelfPlaySeriesResult series = selfPlayRunner.RunSeriesParallel(
                () => CreateAgent(candidate, settings, CandidateAgentId),
                () => CreateAgent(incumbent, settings, IncumbentAgentId),
                settings.GameCount,
                settings.FirstSeed,
                alternateSeats: true,
                maxDegreeOfParallelism: settings.WorkerCount);
            return ModelEvaluationResult.FromSeries(series, settings.MinimumWinRate);
        }

        private static MctsAgent CreateAgent(
            IPolicyValueEvaluator evaluator,
            ModelEvaluationSettings settings,
            string id)
        {
            return new MctsAgent(
                settings.IterationCount,
                settings.RolloutDepth,
                settings.CandidateLimit,
                id: id,
                evaluator: evaluator,
                allowVoluntaryPass: settings.AllowVoluntaryPass,
                rootVisitSamplingMoveCount: OpeningSamplingMoveCount,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
        }
    }

    public sealed class ModelEvaluationSettings
    {
        public int GameCount { get; }
        public int FirstSeed { get; }
        public int IterationCount { get; }
        public int RolloutDepth { get; }
        public int CandidateLimit { get; }
        public int WorkerCount { get; }
        public double MinimumWinRate { get; }
        public bool AllowVoluntaryPass { get; }

        public ModelEvaluationSettings(
            int gameCount,
            int firstSeed,
            int iterationCount,
            int rolloutDepth,
            int candidateLimit,
            int workerCount,
            double minimumWinRate,
            bool allowVoluntaryPass = false)
        {
            if (gameCount <= 0) throw new ArgumentOutOfRangeException(nameof(gameCount));
            if ((gameCount & 1) != 0)
                throw new ArgumentOutOfRangeException(nameof(gameCount), "先後を同数にするため偶数で指定してください。");
            if (iterationCount <= 0) throw new ArgumentOutOfRangeException(nameof(iterationCount));
            if (rolloutDepth < 0) throw new ArgumentOutOfRangeException(nameof(rolloutDepth));
            if (candidateLimit <= 0) throw new ArgumentOutOfRangeException(nameof(candidateLimit));
            if (workerCount <= 0) throw new ArgumentOutOfRangeException(nameof(workerCount));
            if (double.IsNaN(minimumWinRate)
                || double.IsInfinity(minimumWinRate)
                || minimumWinRate < 0.5d
                || minimumWinRate > 1d)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumWinRate));
            }

            GameCount = gameCount;
            FirstSeed = firstSeed;
            IterationCount = iterationCount;
            RolloutDepth = rolloutDepth;
            CandidateLimit = candidateLimit;
            WorkerCount = workerCount;
            MinimumWinRate = minimumWinRate;
            AllowVoluntaryPass = allowVoluntaryPass;
        }
    }

    public sealed class ModelEvaluationResult
    {
        public SelfPlaySeriesResult Series { get; }
        public int CandidateWins { get; }
        public int IncumbentWins { get; }
        public int CompletedGames { get; }
        public int FailureCount => Series.FailureCount;
        public double CandidateWinRate => CompletedGames == 0
            ? 0d
            : (double)CandidateWins / CompletedGames;
        public double MinimumWinRate { get; }
        public bool IsAccepted => FailureCount == 0
            && CompletedGames == Series.GameCount
            && CandidateWinRate >= MinimumWinRate;

        private ModelEvaluationResult(
            SelfPlaySeriesResult series,
            int candidateWins,
            int incumbentWins,
            double minimumWinRate)
        {
            Series = series;
            CandidateWins = candidateWins;
            IncumbentWins = incumbentWins;
            CompletedGames = candidateWins + incumbentWins;
            MinimumWinRate = minimumWinRate;
        }

        public static ModelEvaluationResult FromSeries(
            SelfPlaySeriesResult series,
            double minimumWinRate)
        {
            if (series == null) throw new ArgumentNullException(nameof(series));
            if (double.IsNaN(minimumWinRate)
                || double.IsInfinity(minimumWinRate)
                || minimumWinRate < 0.5d
                || minimumWinRate > 1d)
            {
                throw new ArgumentOutOfRangeException(nameof(minimumWinRate));
            }

            int candidateWins = 0;
            int incumbentWins = 0;
            foreach (SelfPlayMatchRecord match in series.Matches)
            {
                if (!match.IsValid || !match.Winner.HasValue)
                {
                    continue;
                }

                string winnerId = match.Winner.Value
                    ? match.Player2AgentId
                    : match.Player1AgentId;
                if (winnerId == ModelEvaluationRunner.CandidateAgentId)
                {
                    candidateWins++;
                }
                else if (winnerId == ModelEvaluationRunner.IncumbentAgentId)
                {
                    incumbentWins++;
                }
            }

            return new ModelEvaluationResult(
                series,
                candidateWins,
                incumbentWins,
                minimumWinRate);
        }

        public override string ToString()
        {
            return $"候補 {CandidateWins}勝 / 現行 {IncumbentWins}勝, "
                + $"候補勝率 {CandidateWinRate:P1}, 失敗 {FailureCount}局, "
                + (IsAccepted ? "採用" : "不採用");
        }
    }
}
