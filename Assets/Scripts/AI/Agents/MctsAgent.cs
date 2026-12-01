using System;
using System.Collections.Generic;
using System.Diagnostics;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// モンテカルロ木探索で手を選ぶCPUです。モデル未指定時は従来のロールアウトを使います。
    /// </summary>
    public sealed class MctsAgent : IRyujinAgent, ISearchStatisticsProvider
    {
        public const int DefaultIterationCount = 128;
        public const int DefaultRolloutDepth = 8;
        public const int DefaultCandidateLimit = 16;
        public const double DefaultExplorationConstant = 1.4142135623730951d;
        private const double IntermediateTouchdownPriorMultiplier = 0.05d;
        private const double OpeningCenterPolicyWeight = 0.35d;
        private const double OpeningCenterScoreMultiplier = 100d;
        private const int ForkThreatMinimumForwardDepth = GameState.BoardHeight - 10;
        private const int RootCandidatePoolMultiplier = 2;
        private const int RootNewDragonCandidateLimit = 4;
        private const int RootAdvancingCandidatesPerDragon = 3;
        private const double RootNewDragonPriorRatio = 0.1d;
        private const int GoalwardRouteLookahead = 2;
        private const int GoalwardRouteSearchBudget = 192;
        private const int OpenRouteMinimumWidth = 3;
        private const int StrategicDefenseMinimumFrontDepth = GameState.BoardHeight;
        private const int StrategicDefenseMinimumBlockedMoves = OpenRouteMinimumWidth;
        private const int StrategicDefenseSacrificeBlockedMoves = OpenRouteMinimumWidth * 2;
        private const int StrategicDefenseBlockedMoveRatio = 6;
        private const int DefensiveThirdDragonMinimumOpponentDepth = GameState.BoardHeight + 10;
        private const int OpponentCrowdingMinimumClearance = OpenRouteMinimumWidth;
        private const int NewDragonMinimumSeparation = OpenRouteMinimumWidth * 2;
        private const double ArrivalExplorationWeight = 0.35d;

        private readonly int iterationCount;
        private readonly int rolloutDepth;
        private readonly int candidateLimit;
        private readonly double explorationConstant;
        private readonly IPolicyValueEvaluator evaluator;
        private readonly bool allowVoluntaryPass;
        private readonly int rootVisitSamplingMoveCount;
        private readonly bool useArrivalEvaluation;
        private readonly bool useArrivalInterference;

        public string Id { get; }
        public int IterationCount => iterationCount;
        public int RolloutDepth => rolloutDepth;
        public int CandidateLimit => candidateLimit;
        public IPolicyValueEvaluator Evaluator => evaluator;
        public int RootVisitSamplingMoveCount => rootVisitSamplingMoveCount;
        public bool UseArrivalEvaluation => useArrivalEvaluation;
        public bool UseArrivalInterference => useArrivalEvaluation && useArrivalInterference;
        public int LastArrivalEvaluationCount { get; private set; }
        public MctsSearchStatistics LastSearchStatistics { get; private set; }
        public int TotalSearchCount { get; private set; }
        public long TotalCompletedIterations { get; private set; }
        public long TotalElapsedMilliseconds { get; private set; }

        public MctsAgent(
            int iterationCount = DefaultIterationCount,
            int rolloutDepth = DefaultRolloutDepth,
            int candidateLimit = DefaultCandidateLimit,
            double explorationConstant = DefaultExplorationConstant,
            string id = null,
            IPolicyValueEvaluator evaluator = null,
            bool allowVoluntaryPass = true,
            int rootVisitSamplingMoveCount = 0,
            bool useArrivalEvaluation = false,
            bool useArrivalInterference = true)
        {
            if (iterationCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(iterationCount));
            }

            if (rolloutDepth < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rolloutDepth));
            }

            if (candidateLimit <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(candidateLimit));
            }

            if (double.IsNaN(explorationConstant)
                || double.IsInfinity(explorationConstant)
                || explorationConstant < 0d)
            {
                throw new ArgumentOutOfRangeException(nameof(explorationConstant));
            }

            if (rootVisitSamplingMoveCount < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(rootVisitSamplingMoveCount));
            }

            this.iterationCount = iterationCount;
            this.rolloutDepth = rolloutDepth;
            this.candidateLimit = candidateLimit;
            this.explorationConstant = explorationConstant;
            this.evaluator = evaluator;
            this.allowVoluntaryPass = allowVoluntaryPass;
            this.rootVisitSamplingMoveCount = rootVisitSamplingMoveCount;
            this.useArrivalEvaluation = useArrivalEvaluation;
            this.useArrivalInterference = useArrivalInterference;
            Id = string.IsNullOrWhiteSpace(id)
                ? evaluator == null
                    ? $"mcts-v1-i{iterationCount}-d{rolloutDepth}-c{candidateLimit}"
                    : $"mcts-model-v1-i{iterationCount}-c{candidateLimit}-{evaluator.Id}"
                : id;
            if (useArrivalEvaluation && string.IsNullOrWhiteSpace(id))
            {
                Id += useArrivalInterference ? "-arrival-v3" : "-arrival-base-v1";
            }
        }

        public GameMove SelectMove(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            GameRules rules,
            DeterministicRandom random)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (legalMoves == null || legalMoves.Count == 0)
            {
                throw new ArgumentException("合法手がありません。", nameof(legalMoves));
            }

            if (rules == null)
            {
                throw new ArgumentNullException(nameof(rules));
            }

            if (random == null)
            {
                throw new ArgumentNullException(nameof(random));
            }

            bool rootPlayer = state.CurrentPlayer;
            var stopwatch = Stopwatch.StartNew();
            // P候補はここでは削除せず、安全な既存竜の前進と同じ段階で比較します。
            // 先に削除すると、2本とも詰まった局面で後方配置しか残らなくなるためです。
            IReadOnlyList<GameMove> strategicMoves = legalMoves;
            IReadOnlyList<GameMove> tacticalMoves = GetTacticalRootMoves(
                state,
                strategicMoves,
                rules);
            bool isOpening = !GetHorizontalBounds(state, state.CurrentPlayer).HasCells;
            int rootCandidatePoolSize = isOpening
                ? Math.Min(tacticalMoves.Count, candidateLimit)
                : Math.Min(
                    tacticalMoves.Count,
                    Math.Max(candidateLimit, candidateLimit * RootCandidatePoolMultiplier));
            List<CandidateMove> rootCandidates = GetCandidates(
                state,
                tacticalMoves,
                rules.ShapeCatalog,
                rootCandidatePoolSize,
                rules);
            if (!isOpening)
            {
                rootCandidates = EnsureNewDragonRootCandidates(
                    state,
                    tacticalMoves,
                    rootCandidates,
                    rules);
            }
            rootCandidates = PreferContinuableRootMoves(state, rootCandidates, rules);
            List<CandidateMove> candidatesBeforeGoalThreatFilter = rootCandidates;
            rootCandidates = PreferAnswerableGoalThreats(
                state,
                tacticalMoves,
                rootCandidates,
                rules);
            bool restrictedToGoalThreatAnswers = !ReferenceEquals(
                candidatesBeforeGoalThreatFilter,
                rootCandidates);
            rootCandidates = PreserveSafeTouchdownChoices(
                state,
                strategicMoves,
                rootCandidates,
                rules);
            if (!isOpening)
            {
                if (!restrictedToGoalThreatAnswers)
                {
                    // Earlier filters intentionally remove moves that immediately stall the placed
                    // dragon.  Reintroduce genuine forward moves here so a model-biased dragon head
                    // or a backward detour cannot hide every usable continuation from the root search.
                    // 相手のゴール脅威への安全な回答だけへ絞った局面では、危険な攻撃手を
                    // ここで戻すと防御が無効になるため、その候補集合を維持します。
                    rootCandidates = EnsureAdvancingRootCandidates(
                        state,
                        tacticalMoves,
                        rootCandidates,
                        rules);
                    rootCandidates = EnsureSafeAdvancingRootCandidates(
                        state,
                        tacticalMoves,
                        rootCandidates,
                        rules);
                }
                rootCandidates = PreferStrategicInterceptionMoves(
                    state,
                    tacticalMoves,
                    rootCandidates,
                    rules);
            }
            EvaluateRootContinuationPaths(state, rootCandidates, rules);
            List<CandidateMove> arrivalComparisonCandidates = rootCandidates;
            if (!isOpening && rootCandidates.Count > 1)
            {
                rootCandidates = PreferSafeForwardRootMoves(
                    state,
                    rootCandidates,
                    tacticalMoves,
                    rules);
            }
            rootCandidates = LimitAndNormalizeRootCandidates(rootCandidates, candidateLimit);
            LastArrivalEvaluationCount = 0;
            if (useArrivalEvaluation)
            {
                int minimumComparisonCount = Math.Min(2, candidateLimit);
                List<CandidateMove> candidatesToEvaluate = EnsureMinimumRootCandidates(
                    rootCandidates,
                    arrivalComparisonCandidates,
                    minimumComparisonCount);
                candidatesToEvaluate = LimitAndNormalizeRootCandidates(
                    candidatesToEvaluate,
                    candidateLimit);
                if (candidatesToEvaluate.Count > 1)
                {
                    List<CandidateMove> evaluated = EvaluateRootArrivals(
                        state,
                        candidatesToEvaluate,
                        rules);
                    var evaluatedByMove = new Dictionary<GameMove, CandidateMove>();
                    foreach (CandidateMove candidate in evaluated)
                    {
                        evaluatedByMove[candidate.Move] = candidate;
                    }
                    var retained = new List<CandidateMove>(rootCandidates.Count);
                    foreach (CandidateMove candidate in rootCandidates)
                    {
                        retained.Add(evaluatedByMove.TryGetValue(
                                candidate.Move,
                                out CandidateMove scored)
                            ? scored
                            : candidate);
                    }
                    rootCandidates = NormalizeCandidatePriors(retained);
                }
            }
            var root = new SearchNode(
                state.Clone(),
                null,
                null,
                1d,
                rootCandidates);

            int completedIterations = 0;
            for (int i = 0; i < iterationCount; i++)
            {
                SearchNode node = root;

                while (!node.State.IsFinished && node.UnexpandedMoves.Count == 0 && node.Children.Count > 0)
                {
                    node = SelectChild(node, rootPlayer, random);
                }

                if (!node.State.IsFinished && node.UnexpandedMoves.Count > 0)
                {
                    node = Expand(node, rules);
                }

                double value = RunRollout(node.State, rules, random, rootPlayer);
                Backpropagate(node, value);
                completedIterations++;
            }

            SearchNode best = state.MoveCount < rootVisitSamplingMoveCount
                ? SampleRootChildByVisits(root, random)
                : SelectMostVisitedRootChild(root, random);
            if (best == null)
            {
                throw new InvalidOperationException("MCTSが選択可能な手を展開できませんでした。");
            }

            stopwatch.Stop();
            LastSearchStatistics = CreateStatistics(
                root,
                legalMoves,
                completedIterations,
                stopwatch.ElapsedMilliseconds);
            TotalSearchCount++;
            TotalCompletedIterations += completedIterations;
            TotalElapsedMilliseconds += stopwatch.ElapsedMilliseconds;
            return best.Move;
        }

        private List<CandidateMove> EvaluateRootArrivals(
            GameState state,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            var arrival = new ArrivalPositionEvaluator(rules, useArrivalInterference);
            var scored = new List<CandidateMove>(candidates.Count);
            double maximumPrior = 0d;
            foreach (CandidateMove candidate in candidates)
            {
                GameState next = rules.Clone(state);
                if (!rules.TryApplyMove(next, candidate.Move, out GameResult result))
                {
                    throw new InvalidOperationException(
                        $"距離評価の配置に失敗しました: {result.RejectionReason}");
                }

                double value = arrival.Evaluate(next, state.CurrentPlayer);
                scored.Add(new CandidateMove(candidate.Move, candidate.Prior, value));
                maximumPrior = Math.Max(maximumPrior, candidate.Prior);
                LastArrivalEvaluationCount++;
            }

            // 既存の方策を主とし、到達度評価を補助として使います。
            double priorScale = Math.Max(1e-12d, maximumPrior);
            scored.Sort((left, right) =>
            {
                double leftScore = left.Prior / priorScale * 0.75d
                    + (left.ArrivalValue + 1d) * 0.125d;
                double rightScore = right.Prior / priorScale * 0.75d
                    + (right.ArrivalValue + 1d) * 0.125d;
                int comparison = leftScore.CompareTo(rightScore);
                return comparison != 0
                    ? comparison
                    : CompareMoves(right.Move, left.Move);
            });
            return scored;
        }

        private SearchNode Expand(SearchNode parent, GameRules rules)
        {
            int lastIndex = parent.UnexpandedMoves.Count - 1;
            CandidateMove candidate = parent.UnexpandedMoves[lastIndex];
            parent.UnexpandedMoves.RemoveAt(lastIndex);
            GameMove move = candidate.Move;

            GameState childState = rules.Clone(parent.State);
            if (!rules.TryApplyMove(childState, move, out GameResult result))
            {
                throw new InvalidOperationException($"合法手の展開に失敗しました: {move} ({result.RejectionReason})");
            }

            IReadOnlyList<GameMove> legalMoves = childState.IsFinished
                ? Array.Empty<GameMove>()
                : rules.GetLegalMoves(childState);
            var child = new SearchNode(
                childState,
                parent,
                move,
                candidate.Prior,
                GetCandidates(childState, legalMoves, rules.ShapeCatalog, candidateLimit),
                candidate.ArrivalValue);
            parent.Children.Add(child);
            return child;
        }

        private SearchNode SelectChild(SearchNode parent, bool rootPlayer, DeterministicRandom random)
        {
            double logParentVisits = Math.Log(Math.Max(1, parent.Visits));
            double bestScore = double.NegativeInfinity;
            var bestChildren = new List<SearchNode>();
            bool maximizingRootValue = parent.State.CurrentPlayer == rootPlayer;

            foreach (SearchNode child in parent.Children)
            {
                double meanValue = child.ValueSum / child.Visits;
                double exploitation = maximizingRootValue ? meanValue : -meanValue;
                double exploration = evaluator == null
                    ? explorationConstant * Math.Sqrt(logParentVisits / child.Visits)
                    : explorationConstant * child.Prior * Math.Sqrt(Math.Max(1, parent.Visits))
                        / (1 + child.Visits);
                double score = exploitation + exploration;
                if (parent.Parent == null
                    && (stalledRootMoves.Contains(child.Move)
                        || prematureTouchdownMoves.Contains(child.Move)))
                {
                    score -= 0.2d;
                }
                if (useArrivalEvaluation && parent.Parent == null)
                {
                    score += ArrivalExplorationWeight * child.ArrivalValue
                        / Math.Sqrt(1d + child.Visits);
                }
                if (score > bestScore)
                {
                    bestScore = score;
                    bestChildren.Clear();
                    bestChildren.Add(child);
                }
                else if (score == bestScore)
                {
                    bestChildren.Add(child);
                }
            }

            return bestChildren[random.Next(bestChildren.Count)];
        }

        private double RunRollout(
            GameState source,
            GameRules rules,
            DeterministicRandom random,
            bool rootPlayer)
        {
            if (source.IsFinished)
            {
                return EvaluateState(source, rootPlayer);
            }

            if (evaluator != null)
            {
                PolicyValuePrediction prediction = evaluator.Predict(
                    source,
                    Array.Empty<GameMove>(),
                    rules.ShapeCatalog);
                return source.CurrentPlayer == rootPlayer ? prediction.Value : -prediction.Value;
            }

            GameState rollout = rules.Clone(source);
            for (int depth = 0; depth < rolloutDepth && !rollout.IsFinished; depth++)
            {
                IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(rollout);
                List<CandidateMove> candidates = GetCandidates(
                    rollout,
                    legalMoves,
                    rules.ShapeCatalog,
                    Math.Min(3, candidateLimit));
                GameMove move = candidates[random.Next(candidates.Count)].Move;
                if (!rules.TryApplyMove(rollout, move, out GameResult result))
                {
                    throw new InvalidOperationException($"ロールアウト中の合法手適用に失敗しました: {move} ({result.RejectionReason})");
                }
            }

            return EvaluateState(rollout, rootPlayer);
        }

        private static void Backpropagate(SearchNode node, double value)
        {
            while (node != null)
            {
                node.Visits++;
                node.ValueSum += value;
                node = node.Parent;
            }
        }

        private static SearchNode SelectMostVisitedRootChild(SearchNode root, DeterministicRandom random)
        {
            int bestVisits = -1;
            double bestMean = double.NegativeInfinity;
            var bestChildren = new List<SearchNode>();
            foreach (SearchNode child in root.Children)
            {
                double mean = child.Visits == 0 ? double.NegativeInfinity : child.ValueSum / child.Visits;
                if (child.Visits > bestVisits || (child.Visits == bestVisits && mean > bestMean))
                {
                    bestVisits = child.Visits;
                    bestMean = mean;
                    bestChildren.Clear();
                    bestChildren.Add(child);
                }
                else if (child.Visits == bestVisits && mean == bestMean)
                {
                    bestChildren.Add(child);
                }
            }

            return bestChildren.Count == 0 ? null : bestChildren[random.Next(bestChildren.Count)];
        }

        private static SearchNode SampleRootChildByVisits(SearchNode root, DeterministicRandom random)
        {
            int totalVisits = 0;
            foreach (SearchNode child in root.Children)
            {
                totalVisits = checked(totalVisits + child.Visits);
            }

            if (totalVisits <= 0)
            {
                return null;
            }

            // 自己対戦では連番シードを使うため、低いビットの相関を避けて抽選します。
            int selectedVisit = random.NextForSampling(totalVisits);
            foreach (SearchNode child in root.Children)
            {
                if (selectedVisit < child.Visits)
                {
                    return child;
                }

                selectedVisit -= child.Visits;
            }

            throw new InvalidOperationException("訪問回数に基づく手の抽選に失敗しました。");
        }

        private List<CandidateMove> GetCandidates(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            PieceShapeCatalog catalog,
            int limit,
            GameRules rootRules = null)
        {
            bool suppressPass = !allowVoluntaryPass && ContainsPlacement(legalMoves);
            var scored = new List<ScoredMove>(legalMoves.Count);
            PolicyValuePrediction prediction = evaluator?.Predict(state, legalMoves, catalog);
            HorizontalBounds ownBounds = GetHorizontalBounds(state, state.CurrentPlayer);
            double[] policyScores = CreateCandidatePolicy(
                legalMoves,
                catalog,
                prediction,
                !ownBounds.HasCells);
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            for (int i = 0; i < legalMoves.Count; i++)
            {
                GameMove move = legalMoves[i];
                if (suppressPass && move.IsPass)
                {
                    continue;
                }

                bool isIntermediateTouchdown = move.PieceType == PieceType.td
                    && !IsImmediateWinningMove(state, move, catalog, state.CurrentPlayer);
                double policyScore = policyScores[i]
                    * (isIntermediateTouchdown ? IntermediateTouchdownPriorMultiplier : 1d);
                scored.Add(ScoreMove(state, move, catalog, ownBounds, magnets, policyScore, prediction != null));
            }

            List<ScoredMove> selected = SelectBalancedMoves(scored, limit, catalog);
            if (rootRules != null)
            {
                PreserveSafeContinuableRootMove(state, scored, selected, rootRules);
            }
            selected.Sort(CompareByPrimaryScore);
            int count = selected.Count;
            var candidates = new List<CandidateMove>(count);
            double selectedPriorTotal = 0d;
            for (int i = 0; i < count; i++)
            {
                selectedPriorTotal += Math.Max(0d, selected[i].PolicyScore);
            }

            // 展開時は末尾から取り出すため、評価の高い手が末尾になるよう逆順で格納します。
            for (int i = count - 1; i >= 0; i--)
            {
                double prior = selectedPriorTotal <= 0d
                    ? 1d / count
                    : Math.Max(0d, selected[i].PolicyScore) / selectedPriorTotal;
                candidates.Add(new CandidateMove(selected[i].Move, prior));
            }

            return candidates;
        }

        private static void PreserveSafeContinuableRootMove(
            GameState state,
            List<ScoredMove> scored,
            List<ScoredMove> selected,
            GameRules rules)
        {
            var checkedMoves = new HashSet<GameMove>();
            foreach (ScoredMove candidate in selected)
            {
                checkedMoves.Add(candidate.Move);
                if (IsSafeContinuablePlacement(state, candidate.Move, rules))
                {
                    return;
                }
            }

            // 候補の絞り込みで、前進を継続できる配置をすべて落とさないよう1枠を確保します。
            foreach (ScoredMove candidate in RankMoves(scored, item => item.PrimaryScore))
            {
                if (checkedMoves.Contains(candidate.Move)
                    || !IsSafeContinuablePlacement(state, candidate.Move, rules))
                {
                    continue;
                }

                selected.Sort(CompareByPrimaryScore);
                int replaceIndex = selected.Count - 1;
                for (int i = selected.Count - 1; i >= 0; i--)
                {
                    if (!selected[i].Move.IsPass
                        && selected[i].Move.PieceType != PieceType.td)
                    {
                        replaceIndex = i;
                        break;
                    }
                }
                if (replaceIndex >= 0)
                {
                    selected[replaceIndex] = candidate;
                }
                return;
            }
        }

        private static bool IsSafeContinuablePlacement(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            if (move.IsPass
                || move.PieceType == PieceType.td
                || !KeepsPlacedDragonContinuable(state, move, rules))
            {
                return false;
            }

            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result))
            {
                return false;
            }
            return result.Winner == state.CurrentPlayer
                || (!next.IsFinished
                    && !AllowsImmediateOpponentWin(next, rules, !state.CurrentPlayer));
        }

        private static double[] CreateCandidatePolicy(
            IReadOnlyList<GameMove> legalMoves,
            PieceShapeCatalog catalog,
            PolicyValuePrediction prediction,
            bool isOpening)
        {
            var scores = new double[legalMoves.Count];
            for (int i = 0; i < legalMoves.Count; i++)
            {
                scores[i] = prediction == null ? 1d : Math.Max(0d, prediction.Policy[i]);
            }

            if (!isOpening)
            {
                return scores;
            }

            var moveIndices = new Dictionary<GameMove, int>();
            for (int i = 0; i < legalMoves.Count; i++)
            {
                moveIndices[legalMoves[i]] = i;
            }

            var symmetricPolicy = new double[legalMoves.Count];
            var centerPolicy = new double[legalMoves.Count];
            double symmetricTotal = 0d;
            double centerTotal = 0d;
            for (int i = 0; i < legalMoves.Count; i++)
            {
                GameMove move = legalMoves[i];
                GameMove mirrored = PolicyValueFeatureEncoder.MirrorMoveHorizontally(move, catalog);
                double mirroredScore = moveIndices.TryGetValue(mirrored, out int mirroredIndex)
                    ? scores[mirroredIndex]
                    : scores[i];
                symmetricPolicy[i] = (scores[i] + mirroredScore) * 0.5d;
                symmetricTotal += symmetricPolicy[i];

                if (!move.IsPass)
                {
                    double centerDistance = -GetCenterScore(move, catalog);
                    centerPolicy[i] = 1d / (1d + centerDistance);
                    centerTotal += centerPolicy[i];
                }
            }

            for (int i = 0; i < scores.Length; i++)
            {
                double centered = centerTotal > 0d ? centerPolicy[i] / centerTotal : 0d;
                if (prediction == null)
                {
                    scores[i] = centered;
                    continue;
                }

                double symmetric = symmetricTotal > 0d
                    ? symmetricPolicy[i] / symmetricTotal
                    : 1d / Math.Max(1, scores.Length);
                scores[i] = ((1d - OpeningCenterPolicyWeight) * symmetric)
                    + (OpeningCenterPolicyWeight * centered);
            }

            return scores;
        }

        private static List<CandidateMove> PreferContinuableRootMoves(
            GameState state,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            var keepCandidate = new bool[candidates.Count];
            bool hasContinuableNormalMove = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                CandidateMove candidate = candidates[i];
                bool keep = KeepsPlacedDragonContinuable(state, candidate.Move, rules);
                keepCandidate[i] = keep;
                if (!candidate.Move.IsPass &&
                    candidate.Move.PieceType != PieceType.td &&
                    keep)
                {
                    hasContinuableNormalMove = true;
                }
            }

            // 通常駒で伸ばせる候補が一つもない場合は、行き止まりの手も禁止しません。
            // パスやTDが候補に含まれることだけを理由に、必要な通常手を消さないためです。
            if (!hasContinuableNormalMove)
            {
                return candidates;
            }

            var continuable = new List<CandidateMove>(candidates.Count);
            for (int i = 0; i < candidates.Count; i++)
            {
                CandidateMove candidate = candidates[i];
                if (candidate.Move.IsPass ||
                    candidate.Move.PieceType == PieceType.td ||
                    keepCandidate[i])
                {
                    continuable.Add(candidate);
                }
            }

            if (continuable.Count == candidates.Count)
            {
                return candidates;
            }

            double totalPrior = 0d;
            foreach (CandidateMove candidate in continuable)
            {
                totalPrior += candidate.Prior;
            }

            if (totalPrior <= 0d)
            {
                double uniformPrior = 1d / continuable.Count;
                for (int i = 0; i < continuable.Count; i++)
                {
                    continuable[i] = new CandidateMove(continuable[i].Move, uniformPrior);
                }
                return continuable;
            }

            for (int i = 0; i < continuable.Count; i++)
            {
                continuable[i] = new CandidateMove(
                    continuable[i].Move,
                    continuable[i].Prior / totalPrior);
            }
            return continuable;
        }

        private static bool KeepsPlacedDragonContinuable(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            if (move.IsPass || move.PieceType == PieceType.td)
            {
                return true;
            }

            bool player = state.CurrentPlayer;
            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result))
            {
                return false;
            }
            if (result.Winner.HasValue)
            {
                return true;
            }

            PieceOrientation orientation = rules.ShapeCatalog
                .GetOrientations(move.PieceType)[move.Orientation];
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = move.X + tile.X;
                int y = move.Y + tile.Y;
                if (next.TryGetCell(x, y, out BoardCell cell) && cell.Player == player)
                {
                    return rules.HasNormalContinuation(next, player, cell.DragonId);
                }
            }

            return false;
        }

        /// <summary>
        /// ルート局面では、相手の次の一手で竜頭を完全に塞がれる手を避けます。
        /// 安全な手が複数ある場合は、盤面全体の前線を進める手、同じ竜を進める手の順に優先します。
        /// </summary>
        // 1手先だけ伸ばせても、その直後に行き止まりになる候補はルート探索で減点します。
        private readonly HashSet<GameMove> stalledRootMoves = new HashSet<GameMove>();
        private readonly HashSet<GameMove> prematureTouchdownMoves = new HashSet<GameMove>();

        private void EvaluateRootContinuationPaths(
            GameState state,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            stalledRootMoves.Clear();
            prematureTouchdownMoves.Clear();
            if (candidates.Count < 2)
            {
                return;
            }

            var sustainable = new bool[candidates.Count];
            var progressingDragons = new HashSet<int>();
            bool hasSustainablePlacement = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                GameMove move = candidates[i].Move;
                if (move.IsPass || move.PieceType == PieceType.td)
                {
                    continue;
                }

                sustainable[i] = HasForwardContinuationPath(state, move, rules);
                hasSustainablePlacement |= sustainable[i];
                if (sustainable[i]
                    && move.PieceType != PieceType.P
                    && TryGetConnectedDragon(
                        state,
                        move,
                        rules.ShapeCatalog,
                        out int dragonId))
                {
                    progressingDragons.Add(dragonId);
                }
            }

            if (!hasSustainablePlacement)
            {
                return;
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                CandidateMove candidate = candidates[i];
                bool normal = !candidate.Move.IsPass
                    && candidate.Move.PieceType != PieceType.td;
                if (normal && !sustainable[i])
                {
                    stalledRootMoves.Add(candidate.Move);
                }
                if (!candidate.Move.IsPass
                    && candidate.Move.PieceType == PieceType.td
                    && TryGetConnectedDragon(
                        state,
                        candidate.Move,
                        rules.ShapeCatalog,
                        out int dragonId)
                    && progressingDragons.Contains(dragonId)
                    && !IsImmediateWinningMove(
                        state,
                        candidate.Move,
                        rules.ShapeCatalog,
                        state.CurrentPlayer))
                {
                    prematureTouchdownMoves.Add(candidate.Move);
                }
            }
        }

        private static bool TryGetConnectedDragon(
            GameState state,
            GameMove move,
            PieceShapeCatalog catalog,
            out int dragonId)
        {
            foreach (GridPoint tile in catalog.GetOrientations(move.PieceType)[move.Orientation].Tiles)
            {
                foreach (GridPoint offset in ContinuationNeighborOffsets)
                {
                    if (state.TryGetCell(
                            move.X + tile.X + offset.X,
                            move.Y + tile.Y + offset.Y,
                            out BoardCell cell)
                        && cell.Player == state.CurrentPlayer)
                    {
                        dragonId = cell.DragonId;
                        return true;
                    }
                }
            }

            dragonId = -1;
            return false;
        }

        private static bool HasForwardContinuationPath(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            if (!rules.TryApplyMoveForPlayer(
                    state,
                    player,
                    move,
                    out GameState next,
                    out GameResult result))
            {
                return false;
            }
            if (result.Winner.HasValue)
            {
                return true;
            }

            GridPoint firstTile = rules.ShapeCatalog
                .GetOrientations(move.PieceType)[move.Orientation]
                .Tiles[0];
            if (!next.TryGetCell(
                    move.X + firstTile.X,
                    move.Y + firstTile.Y,
                    out BoardCell placed))
            {
                return false;
            }

            int frontier = -1;
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (next.TryGetCell(x, y, out BoardCell cell)
                        && cell.Player == player
                        && cell.DragonId == placed.DragonId)
                    {
                        frontier = Math.Max(
                            frontier,
                            player ? GameState.BoardHeight - 1 - y : y);
                    }
                }
            }

            foreach (GameMove continuation in rules.GetLegalMoves(next, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td)
                {
                    continue;
                }

                bool sameDragon = false;
                bool advances = false;
                foreach (GridPoint tile in rules.ShapeCatalog
                    .GetOrientations(continuation.PieceType)[continuation.Orientation]
                    .Tiles)
                {
                    int x = continuation.X + tile.X;
                    int y = continuation.Y + tile.Y;
                    advances |= (player ? GameState.BoardHeight - 1 - y : y) > frontier;
                    foreach (GridPoint offset in ContinuationNeighborOffsets)
                    {
                        if (next.TryGetCell(
                                x + offset.X,
                                y + offset.Y,
                                out BoardCell cell)
                            && cell.Player == player
                            && cell.DragonId == placed.DragonId)
                        {
                            sameDragon = true;
                        }
                    }
                }

                if (!sameDragon || !advances)
                {
                    continue;
                }
                if (rules.TryApplyMoveForPlayer(
                        next,
                        player,
                        continuation,
                        out GameState after,
                        out _)
                    && rules.HasNormalContinuation(after, player, placed.DragonId))
                {
                    return true;
                }
            }
            return false;
        }

        private static readonly GridPoint[] ContinuationNeighborOffsets =
        {
            new GridPoint(-1, 0),
            new GridPoint(1, 0),
            new GridPoint(0, -1),
            new GridPoint(0, 1),
        };

        private static List<CandidateMove> PreferSafeForwardRootMoves(
            GameState state,
            List<CandidateMove> candidates,
            IReadOnlyList<GameMove> legalMoves,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            Dictionary<int, int> currentUsableFrontDepths = GetUsableFrontDepths(
                state,
                player,
                legalMoves,
                rules.ShapeCatalog);
            Dictionary<int, int> currentFrontDepths = GetDragonFrontDepths(state, player);
            int globalFrontDepth = GetMaximumDepth(currentFrontDepths);
            int startedDragonCount = GameState.InitialStockPerPiece
                - state.GetRemainingPieces(player, PieceType.P);
            var analyses = new List<RootMoveAnalysis>(candidates.Count);
            var newDragonCandidates = new List<CandidateMove>();
            int highestProgressTier = 0;

            foreach (CandidateMove candidate in candidates)
            {
                GameMove move = candidate.Move;
                if (move.PieceType == PieceType.P)
                {
                    newDragonCandidates.Add(candidate);
                    analyses.Add(RootMoveAnalysis.NotAnalyzed(candidate));
                    continue;
                }

                if (move.IsPass
                    || move.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        move,
                        player,
                        rules.ShapeCatalog,
                        out int dragonId))
                {
                    analyses.Add(RootMoveAnalysis.NotAnalyzed(candidate));
                    continue;
                }

                if (!currentUsableFrontDepths.ContainsKey(dragonId)
                    || !currentFrontDepths.TryGetValue(dragonId, out int oldDragonFrontDepth))
                {
                    analyses.Add(RootMoveAnalysis.NotAnalyzed(candidate));
                    continue;
                }

                GameState next = rules.Clone(state);
                if (!rules.TryApplyMove(next, move, out GameResult result)
                    || result.Winner.HasValue)
                {
                    analyses.Add(RootMoveAnalysis.NotAnalyzed(candidate));
                    continue;
                }

                IReadOnlyList<GameMove> continuations = rules.GetLegalMoves(next, player);
                Dictionary<int, int> nextUsableFrontDepths = GetUsableFrontDepths(
                    next,
                    player,
                    continuations,
                    rules.ShapeCatalog);
                Dictionary<int, int> nextFrontDepths = GetDragonFrontDepths(next, player);
                if (!nextUsableFrontDepths.TryGetValue(dragonId, out int newUsableFrontDepth)
                    || !nextFrontDepths.TryGetValue(dragonId, out int newDragonFrontDepth))
                {
                    analyses.Add(RootMoveAnalysis.NotAnalyzed(candidate));
                    continue;
                }

                int progressTier = newDragonFrontDepth > globalFrontDepth
                    ? 3
                    : newDragonFrontDepth > oldDragonFrontDepth
                        ? 2
                        : 1;
                highestProgressTier = Math.Max(highestProgressTier, progressTier);
                analyses.Add(new RootMoveAnalysis(
                    candidate,
                    next,
                    dragonId,
                    progressTier,
                    newUsableFrontDepth));
            }

            // 新しい竜頭も、学習モデルの好みだけで選ばず、壁際の狭さと
            // ゴール方向へ残る配置候補を既存の竜と同じ基準で比較します。
            // 左右の端しか候補がない場合は、手詰まりを避けるため候補を戻します。
            if (newDragonCandidates.Count > 0)
            {
                newDragonCandidates = PreferOpenNewDragonRoutes(
                    state,
                    newDragonCandidates,
                    player,
                    rules);
            }

            // 1本目だけを盤面中央より先まで伸ばし続けると、相手に進路を絞られた後も
            // その竜へ固執しやすくなります。P駒が残っている間は、中央到達を目安に
            // 2本目の竜を作って進路を分散します。
            if (newDragonCandidates.Count > 0
                && ShouldStartSecondDragon(state, player, globalFrontDepth))
            {
                return NormalizeCandidatePriors(newDragonCandidates);
            }
            // 目先の前進量だけでなく、その先も同じ竜をゴール方向へ伸ばせる手を優先します。
            // 最前線が行き止まりなら、少し後方でも進路が続く別の竜へ切り替えます。
            var allSafeGoalwardMoves = new List<RootMoveAnalysis>();
            var safeGoalwardMoves = new List<RootMoveAnalysis>();
            var headForcingGoalwardMoves = new List<RootMoveAnalysis>();
            int bestGoalwardTier = 0;
            int bestGoalwardFrontDepth = int.MinValue;
            foreach (RootMoveAnalysis analysis in analyses)
            {
                bool forcesOpponentHead = analysis.ProgressTier >= 2
                    && ForcesOpponentToUseDragonHeadToStop(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                bool allowsImmediateStop = analysis.ProgressTier >= 2
                    && AllowsOpponentToStopDragon(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                bool allowsFollowingStop = analysis.ProgressTier >= 2
                    && AllowsOpponentToForceDragonStopOnFollowingTurn(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                bool hasGoalwardChain = analysis.ProgressTier >= 2
                    && HasGoalwardPlacementChain(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                if (analysis.ProgressTier < 2
                    || (!forcesOpponentHead
                        && (allowsImmediateStop || allowsFollowingStop))
                    || !hasGoalwardChain)
                {
                    continue;
                }

                allSafeGoalwardMoves.Add(analysis);

                if (analysis.ProgressTier > bestGoalwardTier
                    || (analysis.ProgressTier == bestGoalwardTier
                        && analysis.FrontDepth > bestGoalwardFrontDepth))
                {
                    safeGoalwardMoves.Clear();
                    headForcingGoalwardMoves.Clear();
                    bestGoalwardTier = analysis.ProgressTier;
                    bestGoalwardFrontDepth = analysis.FrontDepth;
                }
                if (analysis.ProgressTier == bestGoalwardTier
                    && analysis.FrontDepth == bestGoalwardFrontDepth)
                {
                    safeGoalwardMoves.Add(analysis);
                    if (forcesOpponentHead)
                    {
                        headForcingGoalwardMoves.Add(analysis);
                    }
                }
            }
            if (safeGoalwardMoves.Count > 0)
            {
                bool hasUncrowdedSafeRoute = false;
                foreach (RootMoveAnalysis analysis in allSafeGoalwardMoves)
                {
                    GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                    if (freedom.ReachesGoal
                        && freedom.OpponentClearance > OpponentCrowdingMinimumClearance)
                    {
                        hasUncrowdedSafeRoute = true;
                        break;
                    }
                }
                if (newDragonCandidates.Count > 0
                    && !hasUncrowdedSafeRoute
                    && ShouldStartDefensiveThirdDragon(
                        state,
                        player,
                        newDragonCandidates,
                        rules.ShapeCatalog))
                {
                    return NormalizeCandidatePriors(newDragonCandidates);
                }

                List<RootMoveAnalysis> preferredFrontlineMoves =
                    headForcingGoalwardMoves.Count > 0
                        ? headForcingGoalwardMoves
                        : safeGoalwardMoves;
                // 最前線の手を後でも置ける一方で、別の竜が明確に広いゴール経路を
                // 確保できる場合は、その広い経路を先に使います。小さな幅の差では
                // 最前線を捨てず、3マス以上の差がある場合だけ切り替えます。
                List<RootMoveAnalysis> meaningfullyWiderRoutes =
                    headForcingGoalwardMoves.Count == 0
                        ? FindMeaningfullyWiderGoalwardRoutes(
                            allSafeGoalwardMoves,
                            safeGoalwardMoves,
                            player,
                            rules)
                        : new List<RootMoveAnalysis>();
                if (meaningfullyWiderRoutes.Count > 0)
                {
                    return PreferOpenGoalwardRoutes(
                        meaningfullyWiderRoutes,
                        player,
                        rules);
                }

                List<CandidateMove> preferredSafeAdvance = PreferOpenGoalwardRoutes(
                    preferredFrontlineMoves,
                    player,
                    rules);
                GoalwardRouteFreedom bestAdvanceFreedom = default;
                bool hasAdvanceFreedom = false;
                foreach (RootMoveAnalysis analysis in preferredFrontlineMoves)
                {
                    GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                    if (!hasAdvanceFreedom || freedom.CompareTo(bestAdvanceFreedom) > 0)
                    {
                        bestAdvanceFreedom = freedom;
                        hasAdvanceFreedom = true;
                    }
                }

                // A short advance into a one-cell bottleneck can be worse than keeping the
                // existing front and changing to a wide route.  Only make this trade when the
                // detour reaches a wider corridor farther toward the goal and does not abandon
                // the currently usable front more than another available detour.
                if (hasAdvanceFreedom
                    && bestAdvanceFreedom.ReachesGoal
                    && (bestAdvanceFreedom.MinimumGoalwardCrossings
                            <= OpponentCrowdingMinimumClearance * 2
                        || bestAdvanceFreedom.OpponentClearance
                            <= OpponentCrowdingMinimumClearance))
                {
                    var openReroutes = new List<RootMoveAnalysis>();
                    foreach (RootMoveAnalysis analysis in analyses)
                    {
                        if (analysis.ProgressTier != 1
                            || AllowsOpponentToStopDragon(
                                analysis.StateAfterMove,
                                player,
                                analysis.DragonId,
                                analysis.FrontDepth,
                                rules)
                            || AllowsOpponentToForceDragonStopOnFollowingTurn(
                                analysis.StateAfterMove,
                                player,
                                analysis.DragonId,
                                analysis.FrontDepth,
                                rules)
                            || !HasGoalwardPlacementChain(
                                analysis.StateAfterMove,
                                player,
                                analysis.DragonId,
                                analysis.FrontDepth,
                                rules))
                        {
                            continue;
                        }

                        GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                            analysis.StateAfterMove,
                            player,
                            analysis.DragonId,
                            analysis.FrontDepth,
                            rules);
                        if (!freedom.ReachesGoal
                            || (freedom.MinimumGoalwardCrossings
                                    < bestAdvanceFreedom.MinimumGoalwardCrossings
                                        + OpenRouteMinimumWidth
                                && freedom.WideRowCount
                                    < bestAdvanceFreedom.WideRowCount
                                        + OpenRouteMinimumWidth - 1))
                        {
                            continue;
                        }
                        openReroutes.Add(analysis);
                    }
                    if (openReroutes.Count > 0)
                    {
                        return PreferOpenGoalwardRoutes(openReroutes, player, rules);
                    }
                }

                return preferredSafeAdvance;
            }

            // 既存の竜に安全な進路が残っている間は、3本目の竜頭を消費しません。
            // 相手が十分深く侵入し、安全な前進がない場合だけ防御用の3本目へ切り替えます。
            if (newDragonCandidates.Count > 0
                && ShouldStartDefensiveThirdDragon(
                    state,
                    player,
                    newDragonCandidates,
                    rules.ShapeCatalog))
            {
                return NormalizeCandidatePriors(newDragonCandidates);
            }

            if (highestProgressTier == 0)
            {
                return newDragonCandidates.Count > 0 && startedDragonCount < 2
                    ? NormalizeCandidatePriors(newDragonCandidates)
                    : candidates;
            }

            // まず前進度を落とさず、その中で相手に前方を止められない手を優先します。
            // 安全性だけを理由に後方の手へ逃げると、竜が進まなくなるためです。
            var openFallbackMoves = new List<CandidateMove>();
            GoalwardRouteFreedom bestFallbackFreedom = default;
            bool hasFallbackFreedom = false;
            foreach (RootMoveAnalysis analysis in analyses)
            {
                if (analysis.ProgressTier <= 0
                    || AllowsOpponentToStopDragon(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules)
                    || AllowsOpponentToForceDragonStopOnFollowingTurn(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules))
                {
                    continue;
                }

                GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                    analysis.StateAfterMove,
                    player,
                    analysis.DragonId,
                    analysis.FrontDepth,
                    rules);
                if (analysis.FrontDepth + (OpenRouteMinimumWidth * 2)
                    < globalFrontDepth)
                {
                    continue;
                }
                int comparison = hasFallbackFreedom
                    ? freedom.CompareTo(bestFallbackFreedom)
                    : 1;
                if (comparison > 0)
                {
                    openFallbackMoves.Clear();
                    bestFallbackFreedom = freedom;
                    hasFallbackFreedom = true;
                }
                if (comparison >= 0)
                {
                    openFallbackMoves.Add(analysis.Candidate);
                }
            }

            if (openFallbackMoves.Count > 0)
            {
                return NormalizeCandidatePriors(openFallbackMoves);
            }

            // 前進手がすべて相手の一手で止められる場合も、危険な竜に固執せず
            // P駒が残っていれば新しい竜へ切り替えます。
            if (newDragonCandidates.Count > 0 && startedDragonCount < 2)
            {
                return NormalizeCandidatePriors(newDragonCandidates);
            }

            // 既存竜の前進候補がすべて止められる場合は、目先の前進量だけに固執せず、
            // 横へ迂回する候補も含めてMCTSに比較させます。この局面では学習モデルの
            // 強い好みを一度外し、探索結果と到達評価で選び直します。
            var fallbackDetours = new List<CandidateMove>();
            var fallbackAdvances = new List<CandidateMove>();
            var fallbackMoves = new List<CandidateMove>();
            foreach (RootMoveAnalysis analysis in analyses)
            {
                if (analysis.ProgressTier > 0)
                {
                    var fallback = new CandidateMove(
                        analysis.Candidate.Move,
                        1d,
                        analysis.Candidate.ArrivalValue);
                    fallbackMoves.Add(fallback);
                    if (analysis.ProgressTier >= 2)
                    {
                        fallbackAdvances.Add(fallback);
                    }
                    else
                    {
                        fallbackDetours.Add(fallback);
                    }
                }
            }
            List<CandidateMove> preferredFallback = fallbackAdvances.Count > 0
                ? fallbackAdvances
                : fallbackDetours.Count > 0
                    ? fallbackDetours
                    : fallbackMoves;
            return preferredFallback.Count > 0
                ? NormalizeCandidatePriors(startedDragonCount < 2
                    ? MergeCandidates(preferredFallback, newDragonCandidates)
                    : preferredFallback)
                : candidates;
        }

        /// <summary>
        /// 同じ前進度で安全に伸ばせる候補では、ゴール側の空いた進路を補助的に優先します。
        /// 盤面中央からの距離は使わず、実際に残る空き領域と他の竜からの距離を比較します。
        /// </summary>
        private static List<CandidateMove> PreferOpenGoalwardRoutes(
            List<RootMoveAnalysis> analyses,
            bool player,
            GameRules rules)
        {
            var ranked = new List<GoalwardRouteRanking>(analyses.Count);
            foreach (RootMoveAnalysis analysis in analyses)
            {
                ranked.Add(new GoalwardRouteRanking(
                    analysis,
                    MeasureGoalwardRouteFreedom(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules)));
            }

            ranked.Sort((left, right) =>
            {
                int comparison = right.Freedom.CompareTo(left.Freedom);
                return comparison != 0
                    ? comparison
                    : CompareMoves(left.Analysis.Candidate.Move, right.Analysis.Candidate.Move);
            });

            GoalwardRouteFreedom bestFreedom = ranked[0].Freedom;
            var preferred = new List<CandidateMove>();
            foreach (GoalwardRouteRanking item in ranked)
            {
                if (item.Freedom.CompareTo(bestFreedom) != 0)
                {
                    break;
                }
                preferred.Add(item.Analysis.Candidate);
            }
            return NormalizeCandidatePriors(preferred);
        }

        private static List<RootMoveAnalysis> FindMeaningfullyWiderGoalwardRoutes(
            List<RootMoveAnalysis> allSafeMoves,
            List<RootMoveAnalysis> frontlineMoves,
            bool player,
            GameRules rules)
        {
            GoalwardRouteFreedom bestFrontlineFreedom = default;
            bool hasFrontlineFreedom = false;
            int frontlineFrontDepth = int.MinValue;
            foreach (RootMoveAnalysis analysis in frontlineMoves)
            {
                frontlineFrontDepth = Math.Max(frontlineFrontDepth, analysis.FrontDepth);
                GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                    analysis.StateAfterMove,
                    player,
                    analysis.DragonId,
                    analysis.FrontDepth,
                    rules);
                if (!hasFrontlineFreedom || freedom.CompareTo(bestFrontlineFreedom) > 0)
                {
                    bestFrontlineFreedom = freedom;
                    hasFrontlineFreedom = true;
                }
            }

            GoalwardRouteFreedom bestAlternativeFreedom = default;
            int bestAlternativeFrontDepth = int.MinValue;
            bool hasAlternativeFreedom = false;
            var bestAlternatives = new List<RootMoveAnalysis>();
            bool frontlineIsNarrow =
                bestFrontlineFreedom.ContinuationCount <= OpenRouteMinimumWidth;
            bool frontlineIsOpponentCrowded =
                bestFrontlineFreedom.OpponentClearance
                    < OpponentCrowdingMinimumClearance * 2;
            bool frontlineCanBeCrowdedOut =
                frontlineIsNarrow || frontlineIsOpponentCrowded;
            int requiredWideRowGain = frontlineIsNarrow
                ? OpenRouteMinimumWidth - 1
                : OpenRouteMinimumWidth;
            foreach (RootMoveAnalysis analysis in allSafeMoves)
            {
                // Goalward progress is the first priority. A wider route may break a tie,
                // but it must not replace a healthy safe move that has already reached farther.
                // When the deepest route has fewer than three continuations or is already
                // pressed against an opponent, allow a slightly shallower route to escape.
                if (analysis.FrontDepth < frontlineFrontDepth
                    && !frontlineCanBeCrowdedOut)
                {
                    continue;
                }

                GoalwardRouteFreedom freedom = MeasureGoalwardRouteFreedom(
                    analysis.StateAfterMove,
                    player,
                    analysis.DragonId,
                    analysis.FrontDepth,
                    rules);
                bool escapesCrowdedFrontline = frontlineCanBeCrowdedOut
                    && freedom.ContinuationCount >= OpenRouteMinimumWidth
                    && freedom.OpponentClearance >= OpenRouteMinimumWidth
                    && (freedom.WideRowCount
                            >= bestFrontlineFreedom.WideRowCount + requiredWideRowGain
                        || freedom.MinimumGoalwardCrossings
                            >= bestFrontlineFreedom.MinimumGoalwardCrossings
                                + OpenRouteMinimumWidth);

                if ((!freedom.ReachesGoal && bestFrontlineFreedom.ReachesGoal)
                    || !(freedom.ReachesGoal && !bestFrontlineFreedom.ReachesGoal
                        || escapesCrowdedFrontline
                        || freedom.DeepestWideDepth > bestFrontlineFreedom.DeepestWideDepth
                        || (freedom.DeepestWideDepth == bestFrontlineFreedom.DeepestWideDepth
                            && freedom.MinimumGoalwardCrossings
                                >= bestFrontlineFreedom.MinimumGoalwardCrossings
                                    + OpenRouteMinimumWidth)
                        || (freedom.DeepestWideDepth == bestFrontlineFreedom.DeepestWideDepth
                            && freedom.MinimumGoalwardCrossings
                                >= bestFrontlineFreedom.MinimumGoalwardCrossings
                            && freedom.WideRowCount
                                >= bestFrontlineFreedom.WideRowCount
                                    + OpenRouteMinimumWidth)))
                {
                    continue;
                }

                int alternativeComparison;
                if (!hasAlternativeFreedom)
                {
                    alternativeComparison = 1;
                }
                else if (frontlineIsNarrow)
                {
                    bool sameDragonAsBest = bestAlternatives.Count > 0
                        && analysis.DragonId == bestAlternatives[0].DragonId;
                    if (sameDragonAsBest)
                    {
                        bool isYoungRoute = Math.Max(
                                analysis.FrontDepth,
                                bestAlternativeFrontDepth)
                            < GameState.BoardHeight;
                        int crossingDifference = freedom.MinimumGoalwardCrossings
                            - bestAlternativeFreedom.MinimumGoalwardCrossings;
                        int wideRowDifference = freedom.WideRowCount
                            - bestAlternativeFreedom.WideRowCount;
                        if (isYoungRoute
                            && Math.Abs(crossingDifference) >= OpenRouteMinimumWidth)
                        {
                            alternativeComparison = crossingDifference.CompareTo(0);
                        }
                        else if (isYoungRoute
                            && Math.Abs(wideRowDifference)
                            >= OpenRouteMinimumWidth - 1)
                        {
                            alternativeComparison = wideRowDifference.CompareTo(0);
                        }
                        else
                        {
                            alternativeComparison = analysis.FrontDepth
                                .CompareTo(bestAlternativeFrontDepth);
                        }
                        if (alternativeComparison == 0)
                        {
                            alternativeComparison = freedom.CompareTo(bestAlternativeFreedom);
                        }
                    }
                    else
                    {
                        bool candidateHasIsolatedRoute =
                            freedom.OpponentClearance >= GameState.BoardHeight;
                        bool bestHasIsolatedRoute =
                            bestAlternativeFreedom.OpponentClearance >= GameState.BoardHeight;
                        alternativeComparison = candidateHasIsolatedRoute
                            .CompareTo(bestHasIsolatedRoute);
                        if (alternativeComparison == 0)
                        {
                            alternativeComparison = analysis.FrontDepth
                                .CompareTo(bestAlternativeFrontDepth);
                        }
                        if (alternativeComparison == 0)
                        {
                            alternativeComparison = freedom.CompareTo(bestAlternativeFreedom);
                        }
                    }
                }
                else
                {
                    alternativeComparison = freedom.CompareTo(bestAlternativeFreedom);
                    if (alternativeComparison == 0)
                    {
                        alternativeComparison = analysis.FrontDepth
                            .CompareTo(bestAlternativeFrontDepth);
                    }
                }

                if (alternativeComparison > 0)
                {
                    bestAlternatives.Clear();
                    bestAlternativeFrontDepth = analysis.FrontDepth;
                    bestAlternativeFreedom = freedom;
                    hasAlternativeFreedom = true;
                    bestAlternatives.Add(analysis);
                }
                else if (alternativeComparison == 0)
                {
                    bestAlternatives.Add(analysis);
                }
            }

            return hasFrontlineFreedom && hasAlternativeFreedom
                ? bestAlternatives
                : new List<RootMoveAnalysis>();
        }

        private static List<CandidateMove> PreferOpenNewDragonRoutes(
            GameState state,
            List<CandidateMove> candidates,
            bool player,
            GameRules rules)
        {
            if (candidates.Count <= 1)
            {
                return NormalizeCandidatePriors(candidates);
            }

            var awayFromWall = new List<CandidateMove>();
            foreach (CandidateMove candidate in candidates)
            {
                if (GetMinimumWallClearance(candidate.Move, rules.ShapeCatalog)
                    >= OpenRouteMinimumWidth)
                {
                    awayFromWall.Add(candidate);
                }
            }

            List<CandidateMove> routeCandidates = awayFromWall.Count > 0
                ? awayFromWall
                : candidates;
            var separatedFromOwnPieces = new List<CandidateMove>();
            foreach (CandidateMove candidate in routeCandidates)
            {
                if (GetMinimumOwnPieceClearance(
                        state,
                        candidate.Move,
                        player,
                        rules.ShapeCatalog)
                    >= NewDragonMinimumSeparation)
                {
                    separatedFromOwnPieces.Add(candidate);
                }
            }
            if (separatedFromOwnPieces.Count > 0)
            {
                routeCandidates = separatedFromOwnPieces;
            }

            List<CandidateMove> defensivePlacements = GetDefensiveNewDragonPlacements(
                state,
                routeCandidates,
                player,
                rules.ShapeCatalog);
            if (defensivePlacements.Count > 0)
            {
                routeCandidates = defensivePlacements;
            }

            var ranked = new List<NewDragonRouteRanking>(routeCandidates.Count);
            foreach (CandidateMove candidate in routeCandidates)
            {
                if (TryMeasureNewDragonRouteFreedom(
                        state,
                        candidate,
                        player,
                        rules,
                        out GoalwardRouteFreedom freedom))
                {
                    ranked.Add(new NewDragonRouteRanking(candidate, freedom));
                }
            }

            if (ranked.Count == 0)
            {
                return NormalizeCandidatePriors(routeCandidates);
            }

            ranked.Sort((left, right) =>
            {
                int comparison = right.Freedom.CompareForNewDragon(left.Freedom);
                return comparison != 0
                    ? comparison
                    : CompareMoves(left.Candidate.Move, right.Candidate.Move);
            });

            GoalwardRouteFreedom bestFreedom = ranked[0].Freedom;
            var preferred = new List<CandidateMove>();
            foreach (NewDragonRouteRanking item in ranked)
            {
                if (item.Freedom.CompareForNewDragon(bestFreedom) != 0)
                {
                    break;
                }
                preferred.Add(item.Candidate);
            }
            return NormalizeCandidatePriors(preferred);
        }

        private static List<CandidateMove> GetDefensiveNewDragonPlacements(
            GameState state,
            List<CandidateMove> candidates,
            bool player,
            PieceShapeCatalog catalog)
        {
            bool opponent = !player;
            Dictionary<int, int> opponentFrontDepths = GetDragonFrontDepths(
                state,
                opponent);
            int maximumOpponentDepth = GetMaximumDepth(opponentFrontDepths);
            if (maximumOpponentDepth < StrategicDefenseMinimumFrontDepth)
            {
                return new List<CandidateMove>();
            }

            var advancedDragonIds = new HashSet<int>();
            foreach (KeyValuePair<int, int> pair in opponentFrontDepths)
            {
                if (pair.Value >= maximumOpponentDepth - (OpenRouteMinimumWidth * 2))
                {
                    advancedDragonIds.Add(pair.Key);
                }
            }

            var threatFronts = new List<MagnetInfo>();
            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                if (magnet.Player == opponent
                    && advancedDragonIds.Contains(magnet.DragonId)
                    && GetMagnetForwardDepth(magnet.Position, opponent)
                        >= maximumOpponentDepth - (OpenRouteMinimumWidth * 2))
                {
                    threatFronts.Add(magnet);
                }
            }
            if (threatFronts.Count == 0)
            {
                return new List<CandidateMove>();
            }

            int bestHorizontalDistance = int.MaxValue;
            var aligned = new List<CandidateMove>();
            foreach (CandidateMove candidate in candidates)
            {
                if (GetMinimumWallClearance(candidate.Move, catalog)
                        < OpenRouteMinimumWidth
                    || GetMinimumOwnPieceClearance(
                            state,
                            candidate.Move,
                            player,
                            catalog)
                        < NewDragonMinimumSeparation)
                {
                    continue;
                }

                PieceOrientation orientation = catalog
                    .GetOrientations(candidate.Move.PieceType)[candidate.Move.Orientation];
                int distance = int.MaxValue;
                foreach (MagnetPoint local in orientation.Magnets)
                {
                    int worldX2 = (candidate.Move.X * 2) + local.X2;
                    foreach (MagnetInfo threat in threatFronts)
                    {
                        distance = Math.Min(
                            distance,
                            Math.Abs(worldX2 - threat.Position.X2));
                    }
                }

                if (distance < bestHorizontalDistance)
                {
                    aligned.Clear();
                    bestHorizontalDistance = distance;
                }
                if (distance == bestHorizontalDistance)
                {
                    aligned.Add(candidate);
                }
            }

            return aligned;
        }

        private static bool TryMeasureNewDragonRouteFreedom(
            GameState state,
            CandidateMove candidate,
            bool player,
            GameRules rules,
            out GoalwardRouteFreedom freedom)
        {
            freedom = default;
            GameMove move = candidate.Move;
            if (move.PieceType != PieceType.P)
            {
                return false;
            }

            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result)
                || result.Winner.HasValue)
            {
                return false;
            }

            PieceOrientation orientation = rules.ShapeCatalog
                .GetOrientations(move.PieceType)[move.Orientation];
            GridPoint firstTile = orientation.Tiles[0];
            if (!next.TryGetCell(
                    move.X + firstTile.X,
                    move.Y + firstTile.Y,
                    out BoardCell placed))
            {
                return false;
            }

            IReadOnlyList<GameMove> continuations = rules.GetLegalMoves(next, player);
            Dictionary<int, int> frontDepths = GetUsableFrontDepths(
                next,
                player,
                continuations,
                rules.ShapeCatalog);
            if (!frontDepths.TryGetValue(placed.DragonId, out int frontDepth))
            {
                return false;
            }

            freedom = MeasureGoalwardRouteFreedom(
                next,
                player,
                placed.DragonId,
                frontDepth,
                rules);
            return true;
        }

        private static int GetMinimumWallClearance(
            GameMove move,
            PieceShapeCatalog catalog)
        {
            int clearance = GameState.BoardWidth;
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = move.X + tile.X;
                clearance = Math.Min(
                    clearance,
                    Math.Min(x, GameState.BoardWidth - 1 - x));
            }
            return clearance;
        }

        private static int GetMinimumOwnPieceClearance(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            var ownCells = new List<GridPoint>();
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell)
                        && cell.Player == player)
                    {
                        ownCells.Add(new GridPoint(x, y));
                    }
                }
            }

            if (ownCells.Count == 0)
            {
                return GameState.BoardWidth + GameState.BoardHeight;
            }

            int clearance = GameState.BoardWidth + GameState.BoardHeight;
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (GridPoint tile in orientation.Tiles)
            {
                int tileX = move.X + tile.X;
                int tileY = move.Y + tile.Y;
                foreach (GridPoint ownCell in ownCells)
                {
                    clearance = Math.Min(
                        clearance,
                        Math.Abs(tileX - ownCell.X) + Math.Abs(tileY - ownCell.Y));
                }
            }
            return clearance;
        }

        private static GoalwardRouteFreedom MeasureGoalwardRouteFreedom(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            var forwardCells = new HashSet<GridPoint>();
            int continuationCount = 0;
            foreach (GameMove continuation in rules.GetLegalMoves(state, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragon(
                        state,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId,
                        out int connectedDepth)
                    || connectedDragonId != dragonId
                    || connectedDepth < frontDepth
                    || !MoveAddsDeeperMagnet(
                        continuation,
                        player,
                        frontDepth,
                        rules.ShapeCatalog))
                {
                    continue;
                }

                continuationCount++;
                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(continuation.PieceType)[continuation.Orientation];
                foreach (GridPoint tile in orientation.Tiles)
                {
                    forwardCells.Add(new GridPoint(
                        continuation.X + tile.X,
                        continuation.Y + tile.Y));
                }
            }

            MeasureReachableGoalwardArea(
                state,
                player,
                frontDepth,
                forwardCells,
                out bool reachesGoal,
                out int deepestWideDepth,
                out int deepestReachableDepth,
                out int minimumGoalwardCrossings,
                out int wideRowCount,
                out int reachableArea);

            int opponentClearance = GetBestRouteClearance(
                state,
                forwardCells,
                cell => cell.Player != player);
            int otherDragonClearance = GetBestRouteClearance(
                state,
                forwardCells,
                cell => cell.Player == player && cell.DragonId != dragonId);
            int wallClearance = 0;
            foreach (GridPoint cell in forwardCells)
            {
                wallClearance = Math.Max(
                    wallClearance,
                    Math.Min(cell.X, GameState.BoardWidth - 1 - cell.X));
            }

            return new GoalwardRouteFreedom(
                reachesGoal,
                deepestWideDepth,
                deepestReachableDepth,
                minimumGoalwardCrossings,
                wideRowCount,
                reachableArea,
                forwardCells.Count,
                continuationCount,
                opponentClearance,
                otherDragonClearance,
                wallClearance);
        }

        private static void MeasureReachableGoalwardArea(
            GameState state,
            bool player,
            int frontDepth,
            HashSet<GridPoint> startingCells,
            out bool reachesGoal,
            out int deepestWideDepth,
            out int deepestReachableDepth,
            out int minimumGoalwardCrossings,
            out int wideRowCount,
            out int reachableArea)
        {
            reachesGoal = false;
            var visited = new HashSet<GridPoint>();
            var pending = new Queue<GridPoint>();
            foreach (GridPoint cell in startingCells)
            {
                if (IsGoalwardEmptyCell(state, cell, player, frontDepth)
                    && visited.Add(cell))
                {
                    pending.Enqueue(cell);
                }
            }

            while (pending.Count > 0)
            {
                GridPoint cell = pending.Dequeue();
                reachesGoal |= player
                    ? cell.Y == 0
                    : cell.Y == GameState.BoardHeight - 1;
                foreach (GridPoint offset in ContinuationNeighborOffsets)
                {
                    var next = new GridPoint(cell.X + offset.X, cell.Y + offset.Y);
                    if (IsGoalwardEmptyCell(state, next, player, frontDepth)
                        && visited.Add(next))
                    {
                        pending.Enqueue(next);
                    }
                }
            }
            reachableArea = visited.Count;

            deepestWideDepth = int.MinValue;
            deepestReachableDepth = int.MinValue;
            minimumGoalwardCrossings = 0;
            wideRowCount = 0;
            var cellsByDepth = new Dictionary<int, HashSet<int>>();
            foreach (GridPoint cell in visited)
            {
                int depth = player
                    ? GameState.BoardHeight - 1 - cell.Y
                    : cell.Y;
                deepestReachableDepth = Math.Max(deepestReachableDepth, depth * 2);
                if (!cellsByDepth.TryGetValue(depth, out HashSet<int> rowCells))
                {
                    rowCells = new HashSet<int>();
                    cellsByDepth.Add(depth, rowCells);
                }
                rowCells.Add(cell.X);
            }

            int shallowestDepth = int.MaxValue;
            int deepestDepth = int.MinValue;
            foreach (KeyValuePair<int, HashSet<int>> row in cellsByDepth)
            {
                shallowestDepth = Math.Min(shallowestDepth, row.Key);
                deepestDepth = Math.Max(deepestDepth, row.Key);
                if (GetMaximumContiguousWidth(row.Value) >= OpenRouteMinimumWidth)
                {
                    deepestWideDepth = Math.Max(deepestWideDepth, row.Key * 2);
                    wideRowCount++;
                }
            }

            if (shallowestDepth < deepestDepth)
            {
                minimumGoalwardCrossings = int.MaxValue;
                for (int depth = shallowestDepth; depth < deepestDepth; depth++)
                {
                    int crossingCount = CountSharedColumns(
                        cellsByDepth[depth],
                        cellsByDepth[depth + 1]);
                    minimumGoalwardCrossings = Math.Min(
                        minimumGoalwardCrossings,
                        crossingCount);
                }
            }
        }

        private static int GetMaximumContiguousWidth(HashSet<int> rowCells)
        {
            int maximumWidth = 0;
            int currentWidth = 0;
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                if (rowCells.Contains(x))
                {
                    currentWidth++;
                    maximumWidth = Math.Max(maximumWidth, currentWidth);
                }
                else
                {
                    currentWidth = 0;
                }
            }
            return maximumWidth;
        }

        private static int CountSharedColumns(
            HashSet<int> firstRow,
            HashSet<int> secondRow)
        {
            HashSet<int> smallerRow = firstRow.Count <= secondRow.Count
                ? firstRow
                : secondRow;
            HashSet<int> largerRow = ReferenceEquals(smallerRow, firstRow)
                ? secondRow
                : firstRow;
            int count = 0;
            foreach (int x in smallerRow)
            {
                if (largerRow.Contains(x))
                {
                    count++;
                }
            }
            return count;
        }

        private static bool IsGoalwardEmptyCell(
            GameState state,
            GridPoint cell,
            bool player,
            int frontDepth)
        {
            if (cell.X < 0
                || cell.X >= GameState.BoardWidth
                || cell.Y < 0
                || cell.Y >= GameState.BoardHeight
                || state.TryGetCell(cell.X, cell.Y, out _))
            {
                return false;
            }

            int cellDepth = player
                ? GameState.BoardHeight - 1 - cell.Y
                : cell.Y;
            // 接続点は半マス単位なので、1行だけ後方へ回り込む余地を残します。
            return (cellDepth * 2) >= frontDepth - 2;
        }

        private static int GetBestRouteClearance(
            GameState state,
            HashSet<GridPoint> routeCells,
            Func<BoardCell, bool> blocksRoute)
        {
            var blockers = new List<GridPoint>();
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell)
                        && blocksRoute(cell))
                    {
                        blockers.Add(new GridPoint(x, y));
                    }
                }
            }

            int bestClearance = 0;
            foreach (GridPoint routeCell in routeCells)
            {
                int nearest = GameState.BoardWidth + GameState.BoardHeight;
                foreach (GridPoint blocker in blockers)
                {
                    nearest = Math.Min(
                        nearest,
                        Math.Abs(routeCell.X - blocker.X) + Math.Abs(routeCell.Y - blocker.Y));
                }
                bestClearance = Math.Max(bestClearance, nearest);
            }
            return bestClearance;
        }

        private static bool PlacesInOpponentCrowding(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            // 相手駒と直接接する手だけでなく、1マスしか間隔が残らない手も避けます。
            // そのような進路は次の配置場所を奪われやすいため、安全な別経路があれば選びません。
            return GetMinimumOpponentClearance(state, move, player, catalog)
                < OpponentCrowdingMinimumClearance;
        }

        private static int GetMinimumOpponentClearance(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            var opponentCells = new List<GridPoint>();
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell)
                        && cell.Player != player)
                    {
                        opponentCells.Add(new GridPoint(x, y));
                    }
                }
            }

            if (opponentCells.Count == 0)
            {
                return GameState.BoardWidth + GameState.BoardHeight;
            }

            int clearance = GameState.BoardWidth + GameState.BoardHeight;
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = move.X + tile.X;
                int y = move.Y + tile.Y;
                foreach (GridPoint opponentCell in opponentCells)
                {
                    clearance = Math.Min(
                        clearance,
                        Math.Abs(x - opponentCell.X) + Math.Abs(y - opponentCell.Y));
                }
            }
            return clearance;
        }

        private static bool MoveAddsDeeperMagnet(
            GameMove move,
            bool player,
            int frontDepth,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    (move.X * 2) + local.X2,
                    (move.Y * 2) + local.Y2);
                if (GetMagnetForwardDepth(world, player) > frontDepth)
                {
                    return true;
                }
            }
            return false;
        }

        private static int GetMoveMaximumForwardDepth(
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            int maximumDepth = int.MinValue;
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    (move.X * 2) + local.X2,
                    (move.Y * 2) + local.Y2);
                maximumDepth = Math.Max(
                    maximumDepth,
                    GetMagnetForwardDepth(world, player));
            }
            return maximumDepth;
        }

        private List<CandidateMove> EnsureNewDragonRootCandidates(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            var newDragonMoves = new List<GameMove>();
            var fallbackNewDragonMoves = new List<GameMove>();
            foreach (GameMove move in legalMoves)
            {
                if (!move.IsPass && move.PieceType == PieceType.P)
                {
                    fallbackNewDragonMoves.Add(move);
                    if (KeepsPlacedDragonContinuable(state, move, rules))
                    {
                        newDragonMoves.Add(move);
                    }
                }
            }

            if (newDragonMoves.Count == 0)
            {
                newDragonMoves = fallbackNewDragonMoves;
            }

            if (newDragonMoves.Count == 0)
            {
                return candidates;
            }

            List<CandidateMove> newDragonCandidates = GetCandidates(
                state,
                newDragonMoves,
                rules.ShapeCatalog,
                Math.Min(RootNewDragonCandidateLimit, newDragonMoves.Count));
            List<GameMove> separatedNewDragonMoves = GetSeparatedNewDragonMoves(
                state,
                newDragonMoves,
                rules.ShapeCatalog);
            if (separatedNewDragonMoves.Count > 0)
            {
                List<CandidateMove> separatedCandidates = GetCandidates(
                    state,
                    separatedNewDragonMoves,
                    rules.ShapeCatalog,
                    separatedNewDragonMoves.Count);
                newDragonCandidates = MergeCandidates(
                    newDragonCandidates,
                    separatedCandidates);
            }

            // The model's small root allowance can omit the P placement that is closest
            // to an advanced opponent dragon. Add that defensive placement explicitly so
            // it is compared with the model's preferred new-dragon positions.
            var allNewDragonCandidates = new List<CandidateMove>(newDragonMoves.Count);
            double uniformPrior = 1d / newDragonMoves.Count;
            foreach (GameMove move in newDragonMoves)
            {
                allNewDragonCandidates.Add(new CandidateMove(move, uniformPrior));
            }
            List<CandidateMove> defensiveNewDragonCandidates =
                GetDefensiveNewDragonPlacements(
                    state,
                    allNewDragonCandidates,
                    state.CurrentPlayer,
                    rules.ShapeCatalog);
            if (defensiveNewDragonCandidates.Count > 0)
            {
                newDragonCandidates = MergeCandidates(
                    newDragonCandidates,
                    defensiveNewDragonCandidates);
            }

            double existingPriorTotal = 0d;
            foreach (CandidateMove candidate in candidates)
            {
                existingPriorTotal += Math.Max(0d, candidate.Prior);
            }
            double newDragonPriorTotal = 0d;
            foreach (CandidateMove candidate in newDragonCandidates)
            {
                newDragonPriorTotal += Math.Max(0d, candidate.Prior);
            }
            if (existingPriorTotal > 0d && newDragonPriorTotal > 0d)
            {
                double scale = (existingPriorTotal * RootNewDragonPriorRatio)
                    / newDragonPriorTotal;
                for (int i = 0; i < newDragonCandidates.Count; i++)
                {
                    newDragonCandidates[i] = new CandidateMove(
                        newDragonCandidates[i].Move,
                        newDragonCandidates[i].Prior * scale);
                }
            }
            return NormalizeCandidatePriors(MergeCandidates(
                candidates,
                newDragonCandidates));
        }

        private List<CandidateMove> EnsureAdvancingRootCandidates(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            Dictionary<int, int> frontDepths = GetDragonFrontDepths(
                state,
                state.CurrentPlayer);
            var movesByDragon = new Dictionary<int, List<GameMove>>();
            foreach (GameMove move in legalMoves)
            {
                if (move.IsPass
                    || move.PieceType == PieceType.P
                    || move.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        move,
                        state.CurrentPlayer,
                        rules.ShapeCatalog,
                        out int dragonId)
                    || !frontDepths.TryGetValue(dragonId, out int frontDepth)
                    || !MoveAddsDeeperMagnet(
                        move,
                        state.CurrentPlayer,
                        frontDepth,
                        rules.ShapeCatalog))
                {
                    continue;
                }

                if (!movesByDragon.TryGetValue(dragonId, out List<GameMove> moves))
                {
                    moves = new List<GameMove>();
                    movesByDragon[dragonId] = moves;
                }
                moves.Add(move);
            }

            List<CandidateMove> result = candidates;
            foreach (List<GameMove> moves in movesByDragon.Values)
            {
                // A model may rank a visually attractive but immediately blocked placement first.
                // When this dragon has forward moves that still leave a legal continuation, sample
                // from those moves so the small per-dragon root allowance is not wasted on dead ends.
                List<GameMove> candidateMoves = moves;
                var continuableMoves = new List<GameMove>(moves.Count);
                foreach (GameMove move in moves)
                {
                    if (KeepsPlacedDragonContinuable(state, move, rules))
                    {
                        continuableMoves.Add(move);
                    }
                }
                if (continuableMoves.Count > 0)
                {
                    candidateMoves = continuableMoves;
                }

                List<CandidateMove> advancingCandidates = GetCandidates(
                    state,
                    candidateMoves,
                    rules.ShapeCatalog,
                    Math.Min(RootAdvancingCandidatesPerDragon, candidateMoves.Count));
                result = MergeCandidates(result, advancingCandidates);

                // The policy model can strongly prefer a familiar piece even when another
                // continuable placement reaches materially farther toward the goal.  Always
                // expose the deepest placements to the later safety and route comparison.
                int deepestForwardDepth = int.MinValue;
                var deepestMoves = new List<GameMove>();
                foreach (GameMove move in candidateMoves)
                {
                    int moveDepth = GetMoveMaximumForwardDepth(
                        move,
                        state.CurrentPlayer,
                        rules.ShapeCatalog);
                    if (moveDepth > deepestForwardDepth)
                    {
                        deepestForwardDepth = moveDepth;
                        deepestMoves.Clear();
                    }
                    if (moveDepth == deepestForwardDepth)
                    {
                        deepestMoves.Add(move);
                    }
                }
                if (deepestMoves.Count > 0)
                {
                    List<CandidateMove> deepestCandidates = GetCandidates(
                        state,
                        deepestMoves,
                        rules.ShapeCatalog,
                        Math.Min(RootAdvancingCandidatesPerDragon, deepestMoves.Count));
                    result = MergeCandidates(result, deepestCandidates);
                }

            }
            return NormalizeCandidatePriors(result);
        }

        private static List<CandidateMove> EnsureSafeAdvancingRootCandidates(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            Dictionary<int, int> currentUsableFrontDepths = GetUsableFrontDepths(
                state,
                player,
                legalMoves,
                rules.ShapeCatalog);
            Dictionary<int, int> currentFrontDepths = GetDragonFrontDepths(state, player);
            var advancingByDragon = new Dictionary<int, List<RootMoveAnalysis>>();

            foreach (GameMove move in legalMoves)
            {
                if (move.IsPass
                    || move.PieceType == PieceType.P
                    || move.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        move,
                        player,
                        rules.ShapeCatalog,
                        out int dragonId)
                    || !currentUsableFrontDepths.ContainsKey(dragonId)
                    || !currentFrontDepths.TryGetValue(dragonId, out int oldFrontDepth))
                {
                    continue;
                }

                GameState next = rules.Clone(state);
                if (!rules.TryApplyMove(next, move, out GameResult result)
                    || result.Winner.HasValue)
                {
                    continue;
                }

                IReadOnlyList<GameMove> continuations = rules.GetLegalMoves(next, player);
                Dictionary<int, int> nextUsableFrontDepths = GetUsableFrontDepths(
                    next,
                    player,
                    continuations,
                    rules.ShapeCatalog);
                Dictionary<int, int> nextFrontDepths = GetDragonFrontDepths(next, player);
                if (!nextUsableFrontDepths.TryGetValue(dragonId, out int nextUsableFrontDepth)
                    || !nextFrontDepths.TryGetValue(dragonId, out int nextFrontDepth)
                    || nextFrontDepth <= oldFrontDepth)
                {
                    continue;
                }

                if (!advancingByDragon.TryGetValue(
                    dragonId,
                    out List<RootMoveAnalysis> analyses))
                {
                    analyses = new List<RootMoveAnalysis>();
                    advancingByDragon.Add(dragonId, analyses);
                }
                analyses.Add(new RootMoveAnalysis(
                    new CandidateMove(move, 1d),
                    next,
                    dragonId,
                    2,
                    nextUsableFrontDepth));
            }

            List<CandidateMove> resultCandidates = candidates;
            foreach (List<RootMoveAnalysis> analyses in advancingByDragon.Values)
            {
                analyses.Sort((left, right) =>
                {
                    int comparison = right.FrontDepth.CompareTo(left.FrontDepth);
                    return comparison != 0
                        ? comparison
                        : CompareMoves(left.Candidate.Move, right.Candidate.Move);
                });

                int bestSafeFrontDepth = int.MinValue;
                var bestSafeMoves = new List<RootMoveAnalysis>();
                foreach (RootMoveAnalysis analysis in analyses)
                {
                    if (bestSafeMoves.Count > 0
                        && analysis.FrontDepth < bestSafeFrontDepth)
                    {
                        break;
                    }

                    bool forcesOpponentHead = ForcesOpponentToUseDragonHeadToStop(
                        analysis.StateAfterMove,
                        player,
                        analysis.DragonId,
                        analysis.FrontDepth,
                        rules);
                    if ((!forcesOpponentHead
                            && (AllowsOpponentToStopDragon(
                                    analysis.StateAfterMove,
                                    player,
                                    analysis.DragonId,
                                    analysis.FrontDepth,
                                    rules)
                                || AllowsOpponentToForceDragonStopOnFollowingTurn(
                                    analysis.StateAfterMove,
                                    player,
                                    analysis.DragonId,
                                    analysis.FrontDepth,
                                    rules)))
                        || !HasGoalwardPlacementChain(
                            analysis.StateAfterMove,
                            player,
                            analysis.DragonId,
                            analysis.FrontDepth,
                            rules))
                    {
                        continue;
                    }

                    bestSafeFrontDepth = analysis.FrontDepth;
                    bestSafeMoves.Add(analysis);
                }

                if (bestSafeMoves.Count > 0)
                {
                    resultCandidates = MergeCandidates(
                        resultCandidates,
                        PreferOpenGoalwardRoutes(bestSafeMoves, player, rules));
                }
            }

            return NormalizeCandidatePriors(resultCandidates);
        }

        private List<CandidateMove> PreferStrategicInterceptionMoves(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            bool opponent = !player;
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            Dictionary<int, int> opponentFrontDepths = GetDragonFrontDepths(state, opponent);
            var threatsByDragon = new Dictionary<int, List<GameMove>>();
            foreach (GameMove threat in rules.GetLegalMoves(state, opponent))
            {
                if (threat.IsPass
                    || threat.PieceType == PieceType.P
                    || threat.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        threat,
                        opponent,
                        catalog,
                        out int opponentDragonId)
                    || !opponentFrontDepths.TryGetValue(
                        opponentDragonId,
                        out int opponentFrontDepth)
                    || opponentFrontDepth < StrategicDefenseMinimumFrontDepth
                    || !rules.TryApplyMoveForPlayer(
                        state,
                        opponent,
                        threat,
                        out GameState afterThreat,
                        out _)
                    || !GetDragonFrontDepths(afterThreat, opponent).TryGetValue(
                        opponentDragonId,
                        out int nextOpponentFrontDepth)
                    || nextOpponentFrontDepth <= opponentFrontDepth)
                {
                    continue;
                }

                if (!threatsByDragon.TryGetValue(
                    opponentDragonId,
                    out List<GameMove> dragonThreats))
                {
                    dragonThreats = new List<GameMove>();
                    threatsByDragon[opponentDragonId] = dragonThreats;
                }
                dragonThreats.Add(threat);
            }
            if (threatsByDragon.Count == 0)
            {
                return candidates;
            }

            var bestMoves = new List<GameMove>();
            int bestBlockedMoves = 0;
            int bestThreatMoveCount = 1;
            int bestTotalBlockedMoves = 0;
            foreach (GameMove move in legalMoves)
            {
                if (move.IsPass
                    || move.PieceType == PieceType.P
                    || move.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        move,
                        player,
                        catalog,
                        out int ownDragonId)
                    || !KeepsPlacedDragonContinuable(state, move, rules))
                {
                    continue;
                }

                GameState afterMove = rules.Clone(state);
                if (!rules.TryApplyMove(afterMove, move, out _))
                {
                    continue;
                }
                IReadOnlyList<GameMove> ownContinuations = rules.GetLegalMoves(afterMove, player);
                Dictionary<int, int> nextUsableFrontDepths = GetUsableFrontDepths(
                    afterMove,
                    player,
                    ownContinuations,
                    catalog);
                bool frontCanBePushedBack = !nextUsableFrontDepths.TryGetValue(
                        ownDragonId,
                        out int nextFrontDepth)
                    || AllowsOpponentToPushDragonFrontBack(
                        afterMove,
                        player,
                        ownDragonId,
                        nextFrontDepth,
                        rules);

                HashSet<GridPoint> occupiedCells = GetMoveCells(move, catalog);
                int strongestBlockedMoves = 0;
                int strongestThreatMoveCount = 1;
                int totalBlockedMoves = 0;
                foreach (List<GameMove> dragonThreats in threatsByDragon.Values)
                {
                    int blockedMoves = 0;
                    foreach (GameMove threat in dragonThreats)
                    {
                        if (MoveTouchesAnyCell(threat, occupiedCells, catalog))
                        {
                            blockedMoves++;
                        }
                    }
                    totalBlockedMoves += blockedMoves;
                    if ((blockedMoves * strongestThreatMoveCount)
                        > (strongestBlockedMoves * dragonThreats.Count))
                    {
                        strongestBlockedMoves = blockedMoves;
                        strongestThreatMoveCount = dragonThreats.Count;
                    }
                }

                bool completelyStopsStrongestDragon =
                    strongestBlockedMoves == strongestThreatMoveCount;
                if ((ownDragonId < 2 && !completelyStopsStrongestDragon)
                    || strongestBlockedMoves < StrategicDefenseMinimumBlockedMoves
                    || (strongestBlockedMoves * StrategicDefenseBlockedMoveRatio)
                        < strongestThreatMoveCount
                    || AllowsPreparedGoalWin(state, move, rules)
                    || (frontCanBePushedBack
                        && strongestBlockedMoves < StrategicDefenseSacrificeBlockedMoves))
                {
                    continue;
                }

                int ratioComparison = (strongestBlockedMoves * bestThreatMoveCount)
                    .CompareTo(bestBlockedMoves * strongestThreatMoveCount);
                if (ratioComparison > 0
                    || (ratioComparison == 0
                        && (strongestBlockedMoves > bestBlockedMoves
                            || (strongestBlockedMoves == bestBlockedMoves
                                && totalBlockedMoves > bestTotalBlockedMoves))))
                {
                    bestMoves.Clear();
                    bestBlockedMoves = strongestBlockedMoves;
                    bestThreatMoveCount = strongestThreatMoveCount;
                    bestTotalBlockedMoves = totalBlockedMoves;
                }
                if (strongestBlockedMoves == bestBlockedMoves
                    && strongestThreatMoveCount == bestThreatMoveCount
                    && totalBlockedMoves == bestTotalBlockedMoves)
                {
                    bestMoves.Add(move);
                }
            }

            return bestMoves.Count > 0
                ? GetCandidates(state, bestMoves, catalog, bestMoves.Count)
                : candidates;
        }

        private static HashSet<GridPoint> GetMoveCells(
            GameMove move,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            var cells = new HashSet<GridPoint>();
            foreach (GridPoint tile in orientation.Tiles)
            {
                cells.Add(new GridPoint(move.X + tile.X, move.Y + tile.Y));
            }
            return cells;
        }

        private static List<GameMove> GetSeparatedNewDragonMoves(
            GameState state,
            List<GameMove> newDragonMoves,
            PieceShapeCatalog catalog)
        {
            var ranked = new List<NewDragonPlacementRanking>();
            foreach (GameMove move in newDragonMoves)
            {
                int wallClearance = GetMinimumWallClearance(move, catalog);
                int ownClearance = GetMinimumOwnPieceClearance(
                    state,
                    move,
                    state.CurrentPlayer,
                    catalog);
                if (wallClearance < OpenRouteMinimumWidth
                    || ownClearance < NewDragonMinimumSeparation)
                {
                    continue;
                }

                ranked.Add(new NewDragonPlacementRanking(
                    move,
                    Math.Min(wallClearance, ownClearance),
                    ownClearance,
                    wallClearance));
            }

            ranked.Sort((left, right) =>
            {
                int comparison = right.ClearanceFloor.CompareTo(left.ClearanceFloor);
                if (comparison != 0) return comparison;
                comparison = right.OwnClearance.CompareTo(left.OwnClearance);
                if (comparison != 0) return comparison;
                comparison = right.WallClearance.CompareTo(left.WallClearance);
                return comparison != 0
                    ? comparison
                    : CompareMoves(left.Move, right.Move);
            });

            int count = Math.Min(RootNewDragonCandidateLimit, ranked.Count);
            var selected = new List<GameMove>(count);
            for (int i = 0; i < count; i++)
            {
                selected.Add(ranked[i].Move);
            }
            return selected;
        }

        private static List<CandidateMove> MergeCandidates(
            List<CandidateMove> primary,
            List<CandidateMove> additional)
        {
            var merged = new List<CandidateMove>(primary.Count + additional.Count);
            var seen = new HashSet<GameMove>();
            foreach (CandidateMove candidate in primary)
            {
                if (seen.Add(candidate.Move))
                {
                    merged.Add(candidate);
                }
            }
            foreach (CandidateMove candidate in additional)
            {
                if (seen.Add(candidate.Move))
                {
                    merged.Add(candidate);
                }
            }
            return merged;
        }

        private static bool ForcesOpponentToUseDragonHeadToStop(
            GameState stateAfterMove,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            HashSet<GridPoint> continuationCells = GetDragonContinuationCells(
                stateAfterMove,
                player,
                dragonId,
                frontDepth,
                rules);
            if (continuationCells.Count == 0)
            {
                return false;
            }

            bool foundStoppingResponse = false;
            foreach (GameMove response in rules.GetLegalMoves(stateAfterMove))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(response, continuationCells, rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(stateAfterMove);
                if (!rules.TryApplyMove(reply, response, out _)
                    || HasAdvancingDragonContinuation(
                        reply,
                        player,
                        dragonId,
                        frontDepth,
                        rules))
                {
                    continue;
                }

                if (response.PieceType != PieceType.P)
                {
                    return false;
                }
                foundStoppingResponse = true;
            }

            return foundStoppingResponse;
        }

        private static bool AllowsOpponentToStopDragon(
            GameState stateAfterMove,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            HashSet<GridPoint> continuationCells = GetDragonContinuationCells(
                stateAfterMove,
                player,
                dragonId,
                frontDepth,
                rules);
            if (continuationCells.Count == 0)
            {
                return true;
            }

            foreach (GameMove response in rules.GetLegalMoves(stateAfterMove))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(response, continuationCells, rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(stateAfterMove);
                if (!rules.TryApplyMove(reply, response, out _))
                {
                    continue;
                }

                if (!HasAdvancingDragonContinuation(
                        reply,
                        player,
                        dragonId,
                        frontDepth,
                        rules))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AllowsOpponentToPushDragonFrontBack(
            GameState stateAfterMove,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            HashSet<GridPoint> continuationCells = GetDragonContinuationCells(
                stateAfterMove,
                player,
                dragonId,
                frontDepth,
                rules);
            if (continuationCells.Count == 0)
            {
                return true;
            }

            foreach (GameMove response in rules.GetLegalMoves(stateAfterMove))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(response, continuationCells, rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(stateAfterMove);
                if (!rules.TryApplyMove(reply, response, out _))
                {
                    continue;
                }

                IReadOnlyList<GameMove> continuations = rules.GetLegalMoves(reply, player);
                Dictionary<int, int> usableFrontDepths = GetUsableFrontDepths(
                    reply,
                    player,
                    continuations,
                    rules.ShapeCatalog);
                if (!usableFrontDepths.TryGetValue(dragonId, out int remainingFrontDepth)
                    || remainingFrontDepth < frontDepth)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool AllowsOpponentToForceDragonStopOnFollowingTurn(
            GameState stateAfterMove,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            HashSet<GridPoint> continuationCells = GetDragonContinuationCells(
                stateAfterMove,
                player,
                dragonId,
                frontDepth,
                rules);
            if (continuationCells.Count == 0)
            {
                return true;
            }

            foreach (GameMove response in rules.GetLegalMoves(stateAfterMove))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(response, continuationCells, rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(stateAfterMove);
                if (!rules.TryApplyMove(reply, response, out _))
                {
                    continue;
                }

                if (!HasSafeAdvancingDragonContinuation(
                        reply,
                        player,
                        dragonId,
                        frontDepth,
                        rules))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasSafeAdvancingDragonContinuation(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            foreach (GameMove continuation in rules.GetLegalMoves(state, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragon(
                        state,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId,
                        out int connectedDepth)
                    || connectedDragonId != dragonId
                    || connectedDepth < frontDepth
                    || !TryApplyAdvancingDragonMove(
                        state,
                        continuation,
                        player,
                        dragonId,
                        frontDepth,
                        rules,
                        out GameState next,
                        out int nextFrontDepth))
                {
                    continue;
                }

                if (!AllowsOpponentToStopDragon(
                    next,
                    player,
                    dragonId,
                    nextFrontDepth,
                    rules))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasGoalwardPlacementChain(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            int searchBudget = GoalwardRouteSearchBudget;
            return HasGoalwardPlacementChain(
                state,
                player,
                dragonId,
                frontDepth,
                rules,
                GoalwardRouteLookahead,
                ref searchBudget);
        }

        private static bool HasGoalwardPlacementChain(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules,
            int remainingPlacements,
            ref int searchBudget)
        {
            if (CountWinningTouchdownTargets(state, player, rules, 1) > 0
                || remainingPlacements <= 0)
            {
                return true;
            }

            foreach (GameMove continuation in rules.GetLegalMoves(state, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragon(
                        state,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId,
                        out int connectedDepth)
                    || connectedDragonId != dragonId
                    || connectedDepth < frontDepth)
                {
                    continue;
                }

                // 探索量の上限に達した場合は「不明」として候補を禁止しません。
                // 明確に進路が途切れる場合だけ悪手として除外します。
                if (searchBudget-- <= 0)
                {
                    return true;
                }

                if (TryApplyAdvancingDragonMove(
                        state,
                        continuation,
                        player,
                        dragonId,
                        frontDepth,
                        rules,
                        out GameState next,
                        out int nextFrontDepth)
                    && HasGoalwardPlacementChain(
                        next,
                        player,
                        dragonId,
                        nextFrontDepth,
                        rules,
                        remainingPlacements - 1,
                        ref searchBudget))
                {
                    return true;
                }
            }

            return false;
        }

        private static HashSet<GridPoint> GetDragonContinuationCells(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            var cells = new HashSet<GridPoint>();
            foreach (GameMove continuation in rules.GetLegalMoves(state, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragon(
                        state,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId,
                        out int connectedDepth)
                    || connectedDragonId != dragonId
                    || connectedDepth < frontDepth
                    || !MoveCreatesDeeperDragonFront(
                        state,
                        continuation,
                        player,
                        dragonId,
                        frontDepth,
                        rules))
                {
                    continue;
                }

                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(continuation.PieceType)[continuation.Orientation];
                foreach (GridPoint tile in orientation.Tiles)
                {
                    cells.Add(new GridPoint(
                        continuation.X + tile.X,
                        continuation.Y + tile.Y));
                }
            }
            return cells;
        }

        private static bool HasAdvancingDragonContinuation(
            GameState state,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            foreach (GameMove continuation in rules.GetLegalMoves(state, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragon(
                        state,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId,
                        out int connectedDepth)
                    || connectedDragonId != dragonId
                    || connectedDepth < frontDepth)
                {
                    continue;
                }

                if (MoveCreatesDeeperDragonFront(
                    state,
                    continuation,
                    player,
                    dragonId,
                    frontDepth,
                    rules))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MoveCreatesDeeperDragonFront(
            GameState state,
            GameMove move,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules)
        {
            return TryApplyAdvancingDragonMove(
                state,
                move,
                player,
                dragonId,
                frontDepth,
                rules,
                out _,
                out _);
        }

        private static bool TryApplyAdvancingDragonMove(
            GameState state,
            GameMove move,
            bool player,
            int dragonId,
            int frontDepth,
            GameRules rules,
            out GameState next,
            out int nextFrontDepth)
        {
            nextFrontDepth = int.MinValue;
            if (!rules.TryApplyMoveForPlayer(
                    state,
                    player,
                    move,
                    out next,
                    out GameResult result))
            {
                return false;
            }

            if (result.Winner == player)
            {
                nextFrontDepth = GetGoalDepth(player);
                return true;
            }

            foreach (MagnetInfo magnet in next.GetMagnets())
            {
                if (magnet.Player == player
                    && magnet.DragonId == dragonId)
                {
                    nextFrontDepth = Math.Max(
                        nextFrontDepth,
                        GetMagnetForwardDepth(magnet.Position, player));
                }
            }

            return nextFrontDepth > frontDepth;
        }

        private static int GetGoalDepth(bool player)
        {
            return (GameState.BoardHeight - 1) * 2;
        }

        private static bool MoveTouchesAnyCell(
            GameMove move,
            HashSet<GridPoint> cells,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (GridPoint tile in orientation.Tiles)
            {
                if (cells.Contains(new GridPoint(move.X + tile.X, move.Y + tile.Y)))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool TryGetConnectedDragonId(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog,
            out int dragonId)
        {
            return TryGetConnectedDragon(
                state,
                move,
                player,
                catalog,
                out dragonId,
                out _);
        }

        private static bool TryGetConnectedDragon(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog,
            out int dragonId,
            out int frontDepth)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                foreach (MagnetInfo magnet in magnets)
                {
                    if (magnet.Player == player && magnet.Position.Equals(world))
                    {
                        dragonId = magnet.DragonId;
                        frontDepth = GetMagnetForwardDepth(magnet.Position, player);
                        return true;
                    }
                }
            }

            dragonId = -1;
            frontDepth = int.MinValue;
            return false;
        }

        private static Dictionary<int, int> GetUsableFrontDepths(
            GameState state,
            bool player,
            IReadOnlyList<GameMove> legalMoves,
            PieceShapeCatalog catalog)
        {
            var depths = new Dictionary<int, int>();
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            foreach (GameMove move in legalMoves)
            {
                if (move.IsPass || move.PieceType == PieceType.P || move.PieceType == PieceType.td)
                {
                    continue;
                }

                PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
                foreach (MagnetPoint local in orientation.Magnets)
                {
                    var world = new MagnetPoint(
                        local.X2 + (move.X * 2),
                        local.Y2 + (move.Y * 2));
                    foreach (MagnetInfo magnet in magnets)
                    {
                        if (magnet.Player != player || !magnet.Position.Equals(world))
                        {
                            continue;
                        }

                        int depth = GetMagnetForwardDepth(magnet.Position, player);
                        if (!depths.TryGetValue(magnet.DragonId, out int current)
                            || depth > current)
                        {
                            depths[magnet.DragonId] = depth;
                        }
                    }
                }
            }

            return depths;
        }

        private static Dictionary<int, int> GetDragonFrontDepths(
            GameState state,
            bool player)
        {
            var depths = new Dictionary<int, int>();
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (!state.TryGetCell(x, y, out BoardCell cell)
                        || cell.Player != player)
                    {
                        continue;
                    }

                    int depth = (player
                        ? (GameState.BoardHeight - 1) - y
                        : y) * 2;
                    if (!depths.TryGetValue(cell.DragonId, out int current)
                        || depth > current)
                    {
                        depths[cell.DragonId] = depth;
                    }
                }
            }

            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                if (magnet.Player != player)
                {
                    continue;
                }

                int depth = GetMagnetForwardDepth(magnet.Position, player);
                if (!depths.TryGetValue(magnet.DragonId, out int current)
                    || depth > current)
                {
                    depths[magnet.DragonId] = depth;
                }
            }
            return depths;
        }

        private static int GetMaximumDepth(Dictionary<int, int> depths)
        {
            int maximum = int.MinValue;
            foreach (int depth in depths.Values)
            {
                maximum = Math.Max(maximum, depth);
            }
            return maximum;
        }

        private static bool ShouldStartSecondDragon(
            GameState state,
            bool player,
            int globalFrontDepth)
        {
            int startedDragonCount = GameState.InitialStockPerPiece
                - state.GetRemainingPieces(player, PieceType.P);

            // 主力が中央へ届くまでは1本目を伸ばし、中央へ届いた時点で
            // 迂回路となる2本目を一度だけ作ります。
            return startedDragonCount == 1
                && globalFrontDepth >= GetGoalDepth(player) / 2;
        }

        private static bool ShouldStartDefensiveThirdDragon(
            GameState state,
            bool player,
            List<CandidateMove> newDragonCandidates,
            PieceShapeCatalog catalog)
        {
            int startedDragonCount = GameState.InitialStockPerPiece
                - state.GetRemainingPieces(player, PieceType.P);
            int opponentFrontDepth = GetMaximumDepth(GetDragonFrontDepths(state, !player));
            return startedDragonCount == 2
                && opponentFrontDepth >= DefensiveThirdDragonMinimumOpponentDepth
                && GetDefensiveNewDragonPlacements(
                    state,
                    newDragonCandidates,
                    player,
                    catalog).Count > 0;
        }

        private static int GetMagnetForwardDepth(MagnetPoint magnet, bool player)
        {
            return player
                ? ((GameState.BoardHeight - 1) * 2) - magnet.Y2
                : magnet.Y2;
        }

        private static List<CandidateMove> LimitAndNormalizeRootCandidates(
            List<CandidateMove> candidates,
            int limit)
        {
            if (candidates.Count > limit)
            {
                candidates.Sort((left, right) =>
                {
                    int comparison = right.Prior.CompareTo(left.Prior);
                    return comparison != 0
                        ? comparison
                        : CompareMoves(left.Move, right.Move);
                });
                var limited = new List<CandidateMove>(limit);
                var seen = new HashSet<GameMove>();
                int reservedNewDragons = 0;
                foreach (CandidateMove candidate in candidates)
                {
                    if (candidate.Move.PieceType == PieceType.P
                        && limited.Count < limit
                        && reservedNewDragons < RootNewDragonCandidateLimit
                        && seen.Add(candidate.Move))
                    {
                        limited.Add(candidate);
                        reservedNewDragons++;
                    }
                }
                foreach (CandidateMove candidate in candidates)
                {
                    if (limited.Count >= limit)
                    {
                        break;
                    }
                    if (seen.Add(candidate.Move))
                    {
                        limited.Add(candidate);
                    }
                }
                candidates = limited;
            }

            candidates = NormalizeCandidatePriors(candidates);
            candidates.Sort((left, right) =>
            {
                int comparison = left.Prior.CompareTo(right.Prior);
                return comparison != 0
                    ? comparison
                    : CompareMoves(right.Move, left.Move);
            });
            return candidates;
        }

        private static List<CandidateMove> EnsureMinimumRootCandidates(
            List<CandidateMove> preferred,
            List<CandidateMove> fallback,
            int minimumCount)
        {
            if (preferred.Count >= minimumCount)
            {
                return preferred;
            }

            var restored = new List<CandidateMove>(preferred);
            var seen = new HashSet<GameMove>();
            foreach (CandidateMove candidate in preferred)
            {
                seen.Add(candidate.Move);
            }

            var rankedFallback = new List<CandidateMove>(fallback);
            rankedFallback.Sort((left, right) =>
            {
                int comparison = right.Prior.CompareTo(left.Prior);
                return comparison != 0
                    ? comparison
                    : CompareMoves(left.Move, right.Move);
            });
            foreach (CandidateMove candidate in rankedFallback)
            {
                if (seen.Add(candidate.Move))
                {
                    restored.Add(candidate);
                }
                if (restored.Count >= minimumCount)
                {
                    break;
                }
            }
            return NormalizeCandidatePriors(restored);
        }

        private static List<CandidateMove> NormalizeCandidatePriors(
            List<CandidateMove> candidates)
        {
            double total = 0d;
            foreach (CandidateMove candidate in candidates)
            {
                total += Math.Max(0d, candidate.Prior);
            }

            var normalized = new List<CandidateMove>(candidates.Count);
            double uniform = candidates.Count == 0 ? 0d : 1d / candidates.Count;
            foreach (CandidateMove candidate in candidates)
            {
                double prior = total > 0d
                    ? Math.Max(0d, candidate.Prior) / total
                    : uniform;
                normalized.Add(new CandidateMove(
                    candidate.Move,
                    prior,
                    candidate.ArrivalValue));
            }
            return normalized;
        }

        private static IReadOnlyList<GameMove> GetTacticalRootMoves(
            GameState state,
            IReadOnlyList<GameMove> legalMoves,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            var winningMoves = new List<GameMove>();
            bool hasTouchdownMove = false;
            foreach (GameMove move in legalMoves)
            {
                if (!move.IsPass && move.PieceType == PieceType.td)
                {
                    hasTouchdownMove = true;
                }
                if (IsImmediateWinningMove(state, move, rules.ShapeCatalog, player))
                {
                    winningMoves.Add(move);
                }
            }
            if (winningMoves.Count > 0)
            {
                return winningMoves;
            }

            bool opponent = !player;
            bool passSequenceRisk = state.ConsecutivePasses >= 2;
            bool couldHaveTouchdownThreat = CouldHaveTouchdownThreat(
                state,
                opponent,
                rules.ShapeCatalog);
            var opponentWinningMoves = new List<GameMove>();
            if (couldHaveTouchdownThreat)
            {
                IReadOnlyList<GameMove> opponentMoves = rules.GetLegalTouchdownMoves(state, opponent);
                foreach (GameMove move in opponentMoves)
                {
                    if (IsImmediateWinningMove(state, move, rules.ShapeCatalog, opponent))
                    {
                        opponentWinningMoves.Add(move);
                    }
                }
            }

            IReadOnlyList<GameMove> tacticalMoves = legalMoves;
            // TDで開始P駒が消れると、着手前には重なっていた相手の勝利TDが
            // 置けるようになる場合があるため、TDを含む局面でも確認します。
            bool touchdownMayExposeOpponentWin = hasTouchdownMove
                && couldHaveTouchdownThreat;
            if (opponentWinningMoves.Count > 0
                || passSequenceRisk
                || touchdownMayExposeOpponentWin)
            {
                var blockingMoves = new List<GameMove>();
                foreach (GameMove move in legalMoves)
                {
                    GameState next = rules.Clone(state);
                    if (!rules.TryApplyMove(next, move, out GameResult result))
                    {
                        continue;
                    }
                    if (result.Winner.HasValue)
                    {
                        continue;
                    }
                    bool moveMayExposeOpponentWin = touchdownMayExposeOpponentWin
                        && !move.IsPass
                        && move.PieceType == PieceType.td;
                    if (opponentWinningMoves.Count == 0
                        && !passSequenceRisk
                        && !moveMayExposeOpponentWin)
                    {
                        blockingMoves.Add(move);
                        continue;
                    }
                    if (!AllowsImmediateOpponentWin(next, rules, opponent))
                    {
                        blockingMoves.Add(move);
                    }
                }

                if (blockingMoves.Count == 0)
                {
                    return legalMoves;
                }

                // 安全な配置がなく、パスだけで即敗を避けられる場合はパスを残します。
                tacticalMoves = blockingMoves;
            }

            if (GetOccupiedForwardDepth(state, opponent) < ForkThreatMinimumForwardDepth)
            {
                return tacticalMoves;
            }

            List<GameMove> forkCreatingMoves = FindOpponentForkCreatingMoves(
                state,
                opponent,
                rules);
            if (forkCreatingMoves.Count == 0)
            {
                return tacticalMoves;
            }

            var forkBlockingMoves = new List<GameMove>();
            foreach (GameMove move in tacticalMoves)
            {
                GameState next = rules.Clone(state);
                if (!rules.TryApplyMove(next, move, out GameResult result)
                    || result.Winner.HasValue)
                {
                    continue;
                }

                bool allowsKnownFork = AllowsOpponentGoalFork(
                    next,
                    forkCreatingMoves,
                    rules,
                    opponent);
                if (!allowsKnownFork)
                {
                    forkBlockingMoves.Add(move);
                }
            }

            if (forkBlockingMoves.Count > 0)
            {
                return forkBlockingMoves;
            }

            // 即時敗北の事前検査がパスだけを残しても、そのパスが二股を許す場合は、
            // 元の合法手から二股を止められる盤上の防御を探し直します。
            if (tacticalMoves.Count == 1
                && tacticalMoves[0].IsPass
                && legalMoves.Count > 1)
            {
                var boardDefenses = new List<GameMove>();
                int minimumRemainingForks = int.MaxValue;
                foreach (GameMove move in legalMoves)
                {
                    if (move.IsPass)
                    {
                        continue;
                    }
                    GameState next = rules.Clone(state);
                    if (!rules.TryApplyMove(next, move, out GameResult result)
                        || result.Winner.HasValue)
                    {
                        continue;
                    }
                    int remainingForks = 0;
                    foreach (GameMove forkMove in forkCreatingMoves)
                    {
                        GameState afterFork = rules.Clone(next);
                        if (rules.TryApplyMove(
                                afterFork,
                                forkMove,
                                out GameResult forkResult)
                            && !forkResult.Winner.HasValue
                            && CountWinningTouchdownTargets(
                                afterFork,
                                opponent,
                                rules,
                                2) >= 2)
                        {
                            remainingForks++;
                        }
                    }
                    if (remainingForks < minimumRemainingForks)
                    {
                        boardDefenses.Clear();
                        minimumRemainingForks = remainingForks;
                    }
                    if (remainingForks == minimumRemainingForks)
                    {
                        boardDefenses.Add(move);
                    }
                }
                if (boardDefenses.Count > 0
                    && minimumRemainingForks < forkCreatingMoves.Count)
                {
                    return boardDefenses;
                }
            }

            return tacticalMoves;
        }

        private static IReadOnlyList<GameMove> AvoidIntermediateTouchdownsWhenNormalMoveExists(
            GameState state,
            IReadOnlyList<GameMove> moves,
            PieceShapeCatalog catalog)
        {
            bool hasNormalMove = false;
            foreach (GameMove move in moves)
            {
                if (!move.IsPass && move.PieceType != PieceType.td)
                {
                    hasNormalMove = true;
                    break;
                }
            }

            if (!hasNormalMove)
            {
                return moves;
            }

            var result = new List<GameMove>(moves.Count);
            foreach (GameMove move in moves)
            {
                if (move.PieceType != PieceType.td
                    || IsImmediateWinningMove(state, move, catalog, state.CurrentPlayer))
                {
                    result.Add(move);
                }
            }

            return result;
        }

        private static bool AllowsImmediateOpponentWin(
            GameState state,
            GameRules rules,
            bool opponent)
        {
            foreach (GameMove response in rules.GetLegalTouchdownMoves(state))
            {
                GameState reply = rules.Clone(state);
                if (rules.TryApplyMove(reply, response, out GameResult knownResult)
                    && knownResult.Winner == opponent)
                {
                    return true;
                }
            }

            if (IsImmediateWinningMove(state, GameMove.Pass(), rules.ShapeCatalog, opponent))
            {
                GameState reply = rules.Clone(state);
                return rules.TryApplyMove(reply, GameMove.Pass(), out GameResult passResult)
                    && passResult.Winner == opponent;
            }

            return false;
        }

        private List<CandidateMove> PreferAnswerableGoalThreats(
            GameState state,
            IReadOnlyList<GameMove> tacticalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            if (GetOccupiedForwardDepth(state, !state.CurrentPlayer)
                < ForkThreatMinimumForwardDepth)
            {
                return candidates;
            }

            var tested = new HashSet<GameMove>();
            var safe = new List<CandidateMove>();
            foreach (CandidateMove candidate in candidates)
            {
                tested.Add(candidate.Move);
                if (!AllowsPreparedGoalWin(state, candidate.Move, rules))
                {
                    safe.Add(candidate);
                }
            }
            if (safe.Count == candidates.Count)
            {
                return candidates;
            }

            // すべて危険な場合だけ、戦術選別を通った残りの配置へ候補を広げます。
            var remaining = new List<GameMove>();
            foreach (GameMove move in tacticalMoves)
            {
                if (!move.IsPass && !tested.Contains(move))
                {
                    remaining.Add(move);
                }
            }
            while (safe.Count == 0 && remaining.Count > 0)
            {
                List<CandidateMove> batch = GetCandidates(
                    state,
                    remaining,
                    rules.ShapeCatalog,
                    candidateLimit);
                foreach (CandidateMove candidate in batch)
                {
                    tested.Add(candidate.Move);
                    if (!AllowsPreparedGoalWin(state, candidate.Move, rules))
                    {
                        safe.Add(candidate);
                    }
                }
                remaining.RemoveAll(move => tested.Contains(move));
            }
            if (safe.Count == 0 && !tested.Contains(GameMove.Pass()))
            {
                foreach (GameMove move in tacticalMoves)
                {
                    if (move.IsPass && !AllowsPreparedGoalWin(state, move, rules))
                    {
                        safe.Add(new CandidateMove(move, 1d));
                        break;
                    }
                }
            }
            if (safe.Count == 0)
            {
                return candidates;
            }

            double total = 0d;
            foreach (CandidateMove candidate in safe)
            {
                total += Math.Max(0d, candidate.Prior);
            }
            for (int i = 0; i < safe.Count; i++)
            {
                safe[i] = new CandidateMove(
                    safe[i].Move,
                    total > 0d
                        ? Math.Max(0d, safe[i].Prior) / total
                        : 1d / safe.Count);
            }
            return safe;
        }

        private List<CandidateMove> PreserveSafeTouchdownChoices(
            GameState state,
            IReadOnlyList<GameMove> tacticalMoves,
            List<CandidateMove> candidates,
            GameRules rules)
        {
            if (candidates.Count == 0
                || candidates.Count >= candidateLimit
                || GetOccupiedForwardDepth(state, !state.CurrentPlayer)
                    < ForkThreatMinimumForwardDepth)
            {
                return candidates;
            }

            var safeMoves = new List<GameMove>();
            foreach (CandidateMove candidate in candidates)
            {
                GameMove move = candidate.Move;
                if (move.IsPass
                    || move.PieceType != PieceType.td
                    || IsImmediateWinningMove(
                        state,
                        move,
                        rules.ShapeCatalog,
                        state.CurrentPlayer)
                    || AllowsPreparedGoalWin(state, move, rules))
                {
                    return candidates;
                }
                safeMoves.Add(move);
            }

            foreach (GameMove move in tacticalMoves)
            {
                if (!move.IsPass
                    && move.PieceType == PieceType.td
                    && !safeMoves.Contains(move)
                    && !AllowsPreparedGoalWin(state, move, rules))
                {
                    safeMoves.Add(move);
                }
            }
            return safeMoves.Count == candidates.Count
                ? candidates
                : GetCandidates(state, safeMoves, rules.ShapeCatalog, candidateLimit);
        }

        private static bool AllowsPreparedGoalWin(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            bool opponent = !player;
            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result))
            {
                return true;
            }
            if (next.IsFinished)
            {
                return result.Winner != player;
            }
            if (AllowsImmediateOpponentWin(next, rules, opponent))
            {
                return true;
            }

            foreach (GameMove setup in rules.GetLegalMoves(next))
            {
                if (setup.IsPass
                    || (setup.PieceType != PieceType.td
                        && !MoveCouldCreateTouchdownThreat(
                            setup,
                            opponent,
                            rules.ShapeCatalog)))
                {
                    continue;
                }
                GameState afterSetup = rules.Clone(next);
                if (!rules.TryApplyMove(afterSetup, setup, out GameResult setupResult))
                {
                    continue;
                }
                if (afterSetup.IsFinished)
                {
                    if (setupResult.Winner == opponent)
                    {
                        return true;
                    }
                    continue;
                }
                if (!HasWinningTouchdown(afterSetup, opponent, rules))
                {
                    continue;
                }

                bool canDefend = false;
                foreach (GameMove defense in rules.GetLegalMoves(afterSetup))
                {
                    GameState afterDefense = rules.Clone(afterSetup);
                    if (!rules.TryApplyMove(
                            afterDefense,
                            defense,
                            out GameResult defenseResult))
                    {
                        continue;
                    }
                    if (defenseResult.Winner == player
                        || (!afterDefense.IsFinished
                            && !AllowsImmediateOpponentWin(
                                afterDefense,
                                rules,
                                opponent)))
                    {
                        canDefend = true;
                        break;
                    }
                }
                if (!canDefend)
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasWinningTouchdown(
            GameState state,
            bool player,
            GameRules rules)
        {
            foreach (GameMove move in rules.GetLegalTouchdownMoves(state, player))
            {
                if (rules.TryApplyMoveForPlayer(
                        state,
                        player,
                        move,
                        out _,
                        out GameResult result)
                    && result.Winner == player)
                {
                    return true;
                }
            }
            return false;
        }

        private static List<GameMove> FindOpponentForkCreatingMoves(
            GameState state,
            bool opponent,
            GameRules rules)
        {
            var result = new List<GameMove>();
            IReadOnlyList<GameMove> opponentMoves = rules.GetLegalMoves(state, opponent);
            foreach (GameMove move in opponentMoves)
            {
                if (move.IsPass || move.PieceType == PieceType.td)
                {
                    continue;
                }

                if (!rules.TryApplyMoveForPlayer(
                        state,
                        opponent,
                        move,
                        out GameState afterMove,
                        out GameResult moveResult)
                    || moveResult.Winner.HasValue)
                {
                    continue;
                }

                if (CountWinningTouchdownTargets(afterMove, opponent, rules, 2) >= 2)
                {
                    result.Add(move);
                }
            }

            return result;
        }

        private static bool AllowsOpponentGoalFork(
            GameState state,
            IReadOnlyList<GameMove> knownForkCreatingMoves,
            GameRules rules,
            bool opponent)
        {
            foreach (GameMove forkMove in knownForkCreatingMoves)
            {
                GameState afterFork = rules.Clone(state);
                if (!rules.TryApplyMove(afterFork, forkMove, out GameResult result)
                    || result.Winner.HasValue)
                {
                    continue;
                }

                if (CountWinningTouchdownTargets(afterFork, opponent, rules, 2) >= 2)
                {
                    return true;
                }
            }

            return false;
        }

        private static int CountWinningTouchdownTargets(
            GameState state,
            bool player,
            GameRules rules,
            int stopAt)
        {
            var targets = new HashSet<MagnetPoint>();
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            foreach (GameMove move in rules.GetLegalTouchdownMoves(state, player))
            {
                if (!IsImmediateWinningMove(state, move, rules.ShapeCatalog, player)
                    || !TryGetConnectedMagnet(move, player, rules.ShapeCatalog, magnets, out MagnetPoint target))
                {
                    continue;
                }

                targets.Add(target);
                if (targets.Count >= stopAt)
                {
                    return targets.Count;
                }
            }

            return targets.Count;
        }

        private static bool TryGetConnectedMagnet(
            GameMove move,
            bool player,
            PieceShapeCatalog catalog,
            IReadOnlyList<MagnetInfo> targets,
            out MagnetPoint connected)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                foreach (MagnetInfo target in targets)
                {
                    if (target.Player == player && target.Position.Equals(world))
                    {
                        connected = world;
                        return true;
                    }
                }
            }

            connected = default;
            return false;
        }

        private static bool MoveCouldCreateTouchdownThreat(
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var target = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                if (MagnetCouldReachGoal(target, player, catalog))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool MagnetCouldReachGoal(
            MagnetPoint target,
            bool player,
            PieceShapeCatalog catalog)
        {
            foreach (PieceOrientation orientation in catalog.GetOrientations(PieceType.td))
            {
                foreach (MagnetPoint localMagnet in orientation.Magnets)
                {
                    int originY2 = target.Y2 - localMagnet.Y2;
                    if ((originY2 & 1) != 0)
                    {
                        continue;
                    }

                    int originY = originY2 / 2;
                    foreach (GridPoint tile in orientation.Tiles)
                    {
                        int y = originY + tile.Y;
                        if ((!player && y == GameState.BoardHeight - 1) || (player && y == 0))
                        {
                            return true;
                        }
                    }
                }
            }

            return false;
        }

        private static bool CouldHaveTouchdownThreat(
            GameState state,
            bool player,
            PieceShapeCatalog catalog)
        {
            foreach (MagnetInfo target in state.GetMagnets())
            {
                if (target.Player != player)
                {
                    continue;
                }

                foreach (PieceOrientation orientation in catalog.GetOrientations(PieceType.td))
                {
                    foreach (MagnetPoint localMagnet in orientation.Magnets)
                    {
                        int originY2 = target.Position.Y2 - localMagnet.Y2;
                        if ((originY2 & 1) != 0)
                        {
                            continue;
                        }

                        int originY = originY2 / 2;
                        foreach (GridPoint tile in orientation.Tiles)
                        {
                            int y = originY + tile.Y;
                            if ((!player && y == GameState.BoardHeight - 1) || (player && y == 0))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static bool IsImmediateWinningMove(
            GameState state,
            GameMove move,
            PieceShapeCatalog catalog,
            bool player)
        {
            if (move.IsPass)
            {
                if (state.ConsecutivePasses != 3)
                {
                    return false;
                }
                bool winner = state.Player1Depth > state.Player2Depth ? false : true;
                return winner == player;
            }
            if (move.PieceType != PieceType.td
                || !catalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation orientation))
            {
                return false;
            }

            foreach (GridPoint tile in orientation.Tiles)
            {
                int y = move.Y + tile.Y;
                if ((!player && y == GameState.BoardHeight - 1) || (player && y == 0))
                {
                    return true;
                }
            }
            return false;
        }

        private static ScoredMove ScoreMove(
            GameState state,
            GameMove move,
            PieceShapeCatalog catalog,
            HorizontalBounds ownBounds,
            IReadOnlyList<MagnetInfo> magnets,
            double policyScore,
            bool hasPolicy)
        {
            if (move.IsPass)
            {
                double passPrimary = hasPolicy ? policyScore : -1000000d;
                return new ScoredMove(
                    move,
                    passPrimary,
                    policyScore,
                    -1d,
                    -1000000d,
                    -1d,
                    -1d,
                    false);
            }

            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            bool isIntermediateTouchdown = move.PieceType == PieceType.td
                && !IsImmediateWinningMove(state, move, catalog, state.CurrentPlayer);
            int tileForwardDepth = 0;
            int moveMinimumX = GameState.BoardWidth;
            int moveMaximumX = -1;
            int opponentContacts = 0;
            int minimumOpponentMagnetDistance = int.MaxValue;
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = tile.X + move.X;
                int y = tile.Y + move.Y;
                int depth = state.CurrentPlayer ? (GameState.BoardHeight - 1) - y : y;
                tileForwardDepth = Math.Max(tileForwardDepth, depth);
                moveMinimumX = Math.Min(moveMinimumX, x);
                moveMaximumX = Math.Max(moveMaximumX, x);

                opponentContacts += IsOpponent(state, x - 1, y, state.CurrentPlayer) ? 1 : 0;
                opponentContacts += IsOpponent(state, x + 1, y, state.CurrentPlayer) ? 1 : 0;
                opponentContacts += IsOpponent(state, x, y - 1, state.CurrentPlayer) ? 1 : 0;
                opponentContacts += IsOpponent(state, x, y + 1, state.CurrentPlayer) ? 1 : 0;

                foreach (MagnetInfo magnet in magnets)
                {
                    if (magnet.Player == state.CurrentPlayer)
                    {
                        continue;
                    }
                    int distance = Math.Abs((x * 2) - magnet.Position.X2)
                        + Math.Abs((y * 2) - magnet.Position.Y2);
                    minimumOpponentMagnetDistance = Math.Min(minimumOpponentMagnetDistance, distance);
                }
            }

            int forwardDepth = GetConnectedMagnetForwardDepth(
                move,
                orientation,
                magnets,
                state.CurrentPlayer);
            if (forwardDepth == int.MinValue)
            {
                // The opening P piece has no existing connection point yet.
                forwardDepth = tileForwardDepth * 2;
            }

            int moveWidth = moveMaximumX - moveMinimumX + 1;
            int oldSpan = ownBounds.HasCells ? ownBounds.MaximumX - ownBounds.MinimumX + 1 : 0;
            int newMinimumX = ownBounds.HasCells ? Math.Min(ownBounds.MinimumX, moveMinimumX) : moveMinimumX;
            int newMaximumX = ownBounds.HasCells ? Math.Max(ownBounds.MaximumX, moveMaximumX) : moveMaximumX;
            int newSpan = newMaximumX - newMinimumX + 1;
            double lateralScore = ((newSpan - oldSpan) * 100d) + (moveWidth * 10d);
            double proximityScore = minimumOpponentMagnetDistance == int.MaxValue
                ? 0d
                : Math.Max(0d, 180d - minimumOpponentMagnetDistance);
            double defenseScore = (opponentContacts * 1000d) + proximityScore + (moveWidth * 20d);
            double centerScore = -Math.Abs(
                (moveMinimumX + moveMaximumX) - (GameState.BoardWidth - 1));
            double primaryScore = hasPolicy
                ? policyScore
                : (forwardDepth * 10000d)
                    + (lateralScore * 10d)
                    + defenseScore
                    + (!ownBounds.HasCells ? centerScore * OpeningCenterScoreMultiplier : 0d);
            return new ScoredMove(
                move,
                primaryScore,
                policyScore,
                forwardDepth,
                centerScore,
                lateralScore,
                defenseScore,
                isIntermediateTouchdown);
        }

        private static int GetConnectedMagnetForwardDepth(
            GameMove move,
            PieceOrientation orientation,
            IReadOnlyList<MagnetInfo> magnets,
            bool player)
        {
            int maximum = int.MinValue;
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                foreach (MagnetInfo magnet in magnets)
                {
                    if (magnet.Player == player && magnet.Position.Equals(world))
                    {
                        maximum = Math.Max(
                            maximum,
                            GetMagnetForwardDepth(magnet.Position, player));
                    }
                }
            }

            return maximum;
        }

        private static double GetCenterScore(GameMove move, PieceShapeCatalog catalog)
        {
            if (move.IsPass)
            {
                return -1000000d;
            }

            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            int minimumX = GameState.BoardWidth;
            int maximumX = -1;
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = move.X + tile.X;
                minimumX = Math.Min(minimumX, x);
                maximumX = Math.Max(maximumX, x);
            }

            return -Math.Abs((minimumX + maximumX) - (GameState.BoardWidth - 1));
        }

        private static List<ScoredMove> SelectBalancedMoves(
            List<ScoredMove> moves,
            int limit,
            PieceShapeCatalog catalog)
        {
            int targetCount = Math.Min(limit, moves.Count);
            var selected = new List<ScoredMove>(targetCount);
            var seen = new HashSet<GameMove>();
            var moveLookup = new Dictionary<GameMove, ScoredMove>();
            foreach (ScoredMove move in moves)
            {
                moveLookup[move.Move] = move;
            }
            List<ScoredMove> preferredMoves = moves.FindAll(item => !item.IsIntermediateTouchdown);
            List<ScoredMove> intermediateTouchdowns = RankMoves(
                moves.FindAll(item => item.IsIntermediateTouchdown),
                item => item.PrimaryScore);

            // 途中TDは竜の先端を閉じるため、通常の延長手を先に調べます。
            // ただし戦略的に必要な局面もあるので、候補枠が複数なら最良の1手だけ残します。
            int reservedTouchdownCount = targetCount > 1
                && preferredMoves.Count > 0
                && intermediateTouchdowns.Count > 0
                    ? 1
                    : 0;
            AddBalancedMoves(
                preferredMoves,
                targetCount - reservedTouchdownCount,
                selected,
                seen,
                moveLookup,
                catalog);

            if (reservedTouchdownCount > 0 && selected.Count < targetCount)
            {
                ScoredMove touchdown = intermediateTouchdowns[0];
                selected.Add(touchdown);
                seen.Add(touchdown.Move);
            }

            AddBalancedMoves(moves, targetCount, selected, seen, moveLookup, catalog);
            return selected;
        }

        private static void AddBalancedMoves(
            List<ScoredMove> moves,
            int targetCount,
            List<ScoredMove> selected,
            HashSet<GameMove> seen,
            Dictionary<GameMove, ScoredMove> moveLookup,
            PieceShapeCatalog catalog)
        {
            var rankings = new[]
            {
                RankMoves(moves, item => item.PrimaryScore),
                RankMoves(moves, item => item.ForwardScore),
                RankMoves(moves, item => item.CenterScore),
                RankMoves(moves, item => item.LateralScore),
                RankMoves(moves, item => item.DefenseScore),
            };
            var indices = new int[rankings.Length];

            while (selected.Count < targetCount)
            {
                bool added = false;
                for (int category = 0; category < rankings.Length && selected.Count < targetCount; category++)
                {
                    List<ScoredMove> ranking = rankings[category];
                    while (indices[category] < ranking.Count
                        && seen.Contains(ranking[indices[category]].Move))
                    {
                        indices[category]++;
                    }
                    if (indices[category] >= ranking.Count)
                    {
                        continue;
                    }

                    ScoredMove move = ranking[indices[category]++];
                    seen.Add(move.Move);
                    selected.Add(move);
                    if (selected.Count < targetCount && !move.Move.IsPass)
                    {
                        GameMove mirrored = PolicyValueFeatureEncoder.MirrorMoveHorizontally(
                            move.Move,
                            catalog);
                        if (!seen.Contains(mirrored)
                            && moveLookup.TryGetValue(mirrored, out ScoredMove mirroredMove))
                        {
                            seen.Add(mirrored);
                            selected.Add(mirroredMove);
                        }
                    }
                    added = true;
                }
                if (!added)
                {
                    break;
                }
            }
        }

        private static List<ScoredMove> RankMoves(
            List<ScoredMove> moves,
            Func<ScoredMove, double> scoreSelector)
        {
            var result = new List<ScoredMove>(moves);
            result.Sort((left, right) =>
            {
                int comparison = scoreSelector(right).CompareTo(scoreSelector(left));
                return comparison != 0 ? comparison : CompareMoves(left.Move, right.Move);
            });
            return result;
        }

        private static int CompareByPrimaryScore(ScoredMove left, ScoredMove right)
        {
            if (left.IsIntermediateTouchdown != right.IsIntermediateTouchdown)
            {
                return left.IsIntermediateTouchdown ? 1 : -1;
            }

            int comparison = right.PrimaryScore.CompareTo(left.PrimaryScore);
            return comparison != 0 ? comparison : CompareMoves(left.Move, right.Move);
        }

        private static HorizontalBounds GetHorizontalBounds(GameState state, bool player)
        {
            int minimumX = GameState.BoardWidth;
            int maximumX = -1;
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell) && cell.Player == player)
                    {
                        minimumX = Math.Min(minimumX, x);
                        maximumX = Math.Max(maximumX, x);
                    }
                }
            }
            return new HorizontalBounds(maximumX >= 0, minimumX, maximumX);
        }

        private static bool IsOpponent(GameState state, int x, int y, bool player)
        {
            return state.TryGetCell(x, y, out BoardCell cell) && cell.Player != player;
        }

        private static bool ContainsPlacement(IReadOnlyList<GameMove> moves)
        {
            for (int i = 0; i < moves.Count; i++)
            {
                if (!moves[i].IsPass)
                {
                    return true;
                }
            }

            return false;
        }

        private static int CompareMoves(GameMove left, GameMove right)
        {
            int comparison = ((int)left.MoveType).CompareTo((int)right.MoveType);
            if (comparison != 0) return comparison;
            if (!left.IsPass && !right.IsPass)
            {
                int leftCenterDistance = Math.Abs((left.X * 2) - (GameState.BoardWidth - 1));
                int rightCenterDistance = Math.Abs((right.X * 2) - (GameState.BoardWidth - 1));
                comparison = leftCenterDistance.CompareTo(rightCenterDistance);
                if (comparison != 0) return comparison;
            }
            comparison = ((int)left.PieceType).CompareTo((int)right.PieceType);
            if (comparison != 0) return comparison;
            comparison = left.Orientation.CompareTo(right.Orientation);
            if (comparison != 0) return comparison;
            comparison = left.Y.CompareTo(right.Y);
            if (comparison != 0) return comparison;

            bool preferRight = ((((int)left.PieceType) + left.Orientation + left.Y) & 1) == 0;
            return preferRight
                ? right.X.CompareTo(left.X)
                : left.X.CompareTo(right.X);
        }

        private static double EvaluateState(GameState state, bool rootPlayer)
        {
            if (state.IsFinished)
            {
                bool player2Won = state.Status == GameStatus.Player2Won;
                return player2Won == rootPlayer ? 1d : -1d;
            }

            int rootOfficialDepth = rootPlayer ? state.Player2Depth : state.Player1Depth;
            int opponentOfficialDepth = rootPlayer ? state.Player1Depth : state.Player2Depth;
            int rootForwardDepth = GetOccupiedForwardDepth(state, rootPlayer);
            int opponentForwardDepth = GetOccupiedForwardDepth(state, !rootPlayer);
            int rootMagnets = 0;
            int opponentMagnets = 0;
            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                if (magnet.Player == rootPlayer)
                {
                    rootMagnets++;
                }
                else
                {
                    opponentMagnets++;
                }
            }

            double official = (rootOfficialDepth - opponentOfficialDepth) / (double)(GameState.BoardHeight - 1);
            double forward = (rootForwardDepth - opponentForwardDepth) / (double)(GameState.BoardHeight - 1);
            double mobility = (rootMagnets - opponentMagnets) / (double)Math.Max(1, rootMagnets + opponentMagnets);
            double value = (official * 0.55d) + (forward * 0.35d) + (mobility * 0.10d);
            return Math.Max(-0.95d, Math.Min(0.95d, value));
        }

        private static int GetOccupiedForwardDepth(GameState state, bool player)
        {
            int maximum = 0;
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (!state.TryGetCell(x, y, out BoardCell cell) || cell.Player != player)
                    {
                        continue;
                    }

                    int depth = player ? (GameState.BoardHeight - 1) - y : y;
                    maximum = Math.Max(maximum, depth);
                }
            }

            return maximum;
        }

        private static MctsSearchStatistics CreateStatistics(
            SearchNode root,
            IReadOnlyList<GameMove> legalMoves,
            int completedIterations,
            long elapsedMilliseconds)
        {
            var searchedChildren = new Dictionary<GameMove, SearchNode>();
            foreach (SearchNode child in root.Children)
            {
                searchedChildren.Add(child.Move, child);
            }

            var moves = new List<MctsMoveStatistics>(legalMoves.Count);
            foreach (GameMove move in legalMoves)
            {
                if (!searchedChildren.TryGetValue(move, out SearchNode child))
                {
                    moves.Add(new MctsMoveStatistics(move, 0, 0d));
                    continue;
                }

                moves.Add(new MctsMoveStatistics(
                    move,
                    child.Visits,
                    child.Visits == 0 ? 0d : child.ValueSum / child.Visits));
            }

            moves.Sort((left, right) => CompareMoves(left.Move, right.Move));
            return new MctsSearchStatistics(completedIterations, elapsedMilliseconds, moves);
        }

        private sealed class SearchNode
        {
            public GameState State { get; }
            public SearchNode Parent { get; }
            public GameMove Move { get; }
            public double Prior { get; }
            public double ArrivalValue { get; }
            public List<CandidateMove> UnexpandedMoves { get; }
            public List<SearchNode> Children { get; } = new List<SearchNode>();
            public int Visits { get; set; }
            public double ValueSum { get; set; }

            public SearchNode(
                GameState state,
                SearchNode parent,
                GameMove move,
                double prior,
                List<CandidateMove> unexpandedMoves,
                double arrivalValue = 0d)
            {
                State = state;
                Parent = parent;
                Move = move;
                Prior = prior;
                ArrivalValue = arrivalValue;
                UnexpandedMoves = unexpandedMoves;
            }
        }

        private readonly struct CandidateMove
        {
            public GameMove Move { get; }
            public double Prior { get; }
            public double ArrivalValue { get; }

            public CandidateMove(GameMove move, double prior, double arrivalValue = 0d)
            {
                Move = move;
                Prior = prior;
                ArrivalValue = arrivalValue;
            }
        }

        private sealed class RootMoveAnalysis
        {
            public CandidateMove Candidate { get; }
            public GameState StateAfterMove { get; }
            public int DragonId { get; }
            public int ProgressTier { get; }
            public int FrontDepth { get; }

            public RootMoveAnalysis(
                CandidateMove candidate,
                GameState stateAfterMove,
                int dragonId,
                int progressTier,
                int frontDepth)
            {
                Candidate = candidate;
                StateAfterMove = stateAfterMove;
                DragonId = dragonId;
                ProgressTier = progressTier;
                FrontDepth = frontDepth;
            }

            public static RootMoveAnalysis NotAnalyzed(CandidateMove candidate)
            {
                return new RootMoveAnalysis(candidate, null, -1, 0, int.MinValue);
            }
        }

        private sealed class GoalwardRouteRanking
        {
            public RootMoveAnalysis Analysis { get; }
            public GoalwardRouteFreedom Freedom { get; }

            public GoalwardRouteRanking(
                RootMoveAnalysis analysis,
                GoalwardRouteFreedom freedom)
            {
                Analysis = analysis;
                Freedom = freedom;
            }
        }

        private sealed class NewDragonRouteRanking
        {
            public CandidateMove Candidate { get; }
            public GoalwardRouteFreedom Freedom { get; }

            public NewDragonRouteRanking(
                CandidateMove candidate,
                GoalwardRouteFreedom freedom)
            {
                Candidate = candidate;
                Freedom = freedom;
            }
        }

        private sealed class NewDragonPlacementRanking
        {
            public GameMove Move { get; }
            public int ClearanceFloor { get; }
            public int OwnClearance { get; }
            public int WallClearance { get; }

            public NewDragonPlacementRanking(
                GameMove move,
                int clearanceFloor,
                int ownClearance,
                int wallClearance)
            {
                Move = move;
                ClearanceFloor = clearanceFloor;
                OwnClearance = ownClearance;
                WallClearance = wallClearance;
            }
        }

        private readonly struct GoalwardRouteFreedom : IComparable<GoalwardRouteFreedom>
        {
            public bool ReachesGoal { get; }
            public int DeepestWideDepth { get; }
            private int DeepestReachableDepth { get; }
            public int MinimumGoalwardCrossings { get; }
            public int WideRowCount { get; }
            private int ReachableArea { get; }
            private int ForwardCellCount { get; }
            public int ContinuationCount { get; }
            public int OpponentClearance { get; }
            private int OtherDragonClearance { get; }
            private int WallClearance { get; }

            public GoalwardRouteFreedom(
                bool reachesGoal,
                int deepestWideDepth,
                int deepestReachableDepth,
                int minimumGoalwardCrossings,
                int wideRowCount,
                int reachableArea,
                int forwardCellCount,
                int continuationCount,
                int opponentClearance,
                int otherDragonClearance,
                int wallClearance)
            {
                ReachesGoal = reachesGoal;
                DeepestWideDepth = deepestWideDepth;
                DeepestReachableDepth = deepestReachableDepth;
                MinimumGoalwardCrossings = minimumGoalwardCrossings;
                WideRowCount = wideRowCount;
                ReachableArea = reachableArea;
                ForwardCellCount = forwardCellCount;
                ContinuationCount = continuationCount;
                OpponentClearance = opponentClearance;
                OtherDragonClearance = otherDragonClearance;
                WallClearance = wallClearance;
            }

            public int CompareTo(GoalwardRouteFreedom other)
            {
                int comparison = CompareGoalwardSpace(other);
                if (comparison != 0) return comparison;
                comparison = WallClearance.CompareTo(other.WallClearance);
                if (comparison != 0) return comparison;
                comparison = OpponentClearance.CompareTo(other.OpponentClearance);
                if (comparison != 0) return comparison;
                return OtherDragonClearance.CompareTo(other.OtherDragonClearance);
            }

            public int CompareForNewDragon(GoalwardRouteFreedom other)
            {
                int comparison = CompareGoalwardSpace(other);
                if (comparison != 0) return comparison;
                comparison = OtherDragonClearance.CompareTo(other.OtherDragonClearance);
                if (comparison != 0) return comparison;
                comparison = OpponentClearance.CompareTo(other.OpponentClearance);
                if (comparison != 0) return comparison;
                return WallClearance.CompareTo(other.WallClearance);
            }

            private int CompareGoalwardSpace(GoalwardRouteFreedom other)
            {
                int comparison = ReachesGoal.CompareTo(other.ReachesGoal);
                if (comparison != 0) return comparison;
                comparison = DeepestWideDepth.CompareTo(other.DeepestWideDepth);
                if (comparison != 0) return comparison;
                comparison = DeepestReachableDepth.CompareTo(other.DeepestReachableDepth);
                if (comparison != 0) return comparison;
                int continuationDifference = ContinuationCount - other.ContinuationCount;
                if (Math.Abs(continuationDifference) >= OpenRouteMinimumWidth)
                {
                    return continuationDifference.CompareTo(0);
                }
                int crossingDifference = MinimumGoalwardCrossings
                    - other.MinimumGoalwardCrossings;
                if (Math.Abs(crossingDifference) >= OpenRouteMinimumWidth)
                {
                    return crossingDifference.CompareTo(0);
                }
                comparison = WideRowCount.CompareTo(other.WideRowCount);
                if (comparison != 0) return comparison;
                comparison = MinimumGoalwardCrossings.CompareTo(other.MinimumGoalwardCrossings);
                if (comparison != 0) return comparison;
                comparison = ReachableArea.CompareTo(other.ReachableArea);
                if (comparison != 0) return comparison;
                comparison = ForwardCellCount.CompareTo(other.ForwardCellCount);
                if (comparison != 0) return comparison;
                return ContinuationCount.CompareTo(other.ContinuationCount);
            }
        }

        private readonly struct ScoredMove
        {
            public GameMove Move { get; }
            public double PrimaryScore { get; }
            public double PolicyScore { get; }
            public double ForwardScore { get; }
            public double CenterScore { get; }
            public double LateralScore { get; }
            public double DefenseScore { get; }
            public bool IsIntermediateTouchdown { get; }

            public ScoredMove(
                GameMove move,
                double primaryScore,
                double policyScore,
                double forwardScore,
                double centerScore,
                double lateralScore,
                double defenseScore,
                bool isIntermediateTouchdown)
            {
                Move = move;
                PrimaryScore = primaryScore;
                PolicyScore = policyScore;
                ForwardScore = forwardScore;
                CenterScore = centerScore;
                LateralScore = lateralScore;
                DefenseScore = defenseScore;
                IsIntermediateTouchdown = isIntermediateTouchdown;
            }
        }

        private readonly struct HorizontalBounds
        {
            public bool HasCells { get; }
            public int MinimumX { get; }
            public int MaximumX { get; }

            public HorizontalBounds(bool hasCells, int minimumX, int maximumX)
            {
                HasCells = hasCells;
                MinimumX = minimumX;
                MaximumX = maximumX;
            }
        }
    }

    /// <summary>
    /// ルート局面で各手を調べた回数と評価です。
    /// </summary>
    public sealed class MctsMoveStatistics
    {
        public GameMove Move { get; }
        public int Visits { get; }
        public double MeanValue { get; }

        public MctsMoveStatistics(GameMove move, int visits, double meanValue)
        {
            Move = move ?? throw new ArgumentNullException(nameof(move));
            Visits = visits;
            MeanValue = meanValue;
        }
    }

    /// <summary>
    /// 直前のMCTS探索にかかった回数と時間です。
    /// </summary>
    public sealed class MctsSearchStatistics
    {
        private readonly List<MctsMoveStatistics> moves;

        public int CompletedIterations { get; }
        public long ElapsedMilliseconds { get; }
        public IReadOnlyList<MctsMoveStatistics> Moves => moves;

        public MctsSearchStatistics(
            int completedIterations,
            long elapsedMilliseconds,
            IEnumerable<MctsMoveStatistics> moves)
        {
            CompletedIterations = completedIterations;
            ElapsedMilliseconds = elapsedMilliseconds;
            this.moves = new List<MctsMoveStatistics>(moves ?? throw new ArgumentNullException(nameof(moves)));
        }
    }
}
