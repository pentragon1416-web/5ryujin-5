using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// Unityのシーン、描画、通信、実時間タイマーを使わずにCPU対戦を実行します。
    /// </summary>
    public sealed class SelfPlayRunner
    {
        public const int DefaultMoveLimit = 512;

        private readonly GameRules rules;

        public int MoveLimit { get; }

        public SelfPlayRunner(GameRules rules = null, int moveLimit = DefaultMoveLimit)
        {
            if (moveLimit <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(moveLimit));
            }

            this.rules = rules ?? new GameRules();
            MoveLimit = moveLimit;
        }

        public SelfPlayMatchRecord RunMatch(IRyujinAgent player1, IRyujinAgent player2, int seed)
        {
            if (player1 == null)
            {
                throw new ArgumentNullException(nameof(player1));
            }

            if (player2 == null)
            {
                throw new ArgumentNullException(nameof(player2));
            }

            var state = new GameState();
            var random = new DeterministicRandom(seed);
            var moves = new List<SelfPlayMoveRecord>();
            int passCount = 0;
            SelfPlayTerminationReason terminationReason = SelfPlayTerminationReason.MoveLimitReached;
            string failureMessage = null;

            try
            {
                while (!state.IsFinished && moves.Count < MoveLimit)
                {
                    IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
                    bool movingPlayer = state.CurrentPlayer;
                    IRyujinAgent agent = movingPlayer ? player2 : player1;
                    GameMove selected = agent.SelectMove(state.Clone(), legalMoves, rules, random);
                    SelfPlaySearchRecord search = agent is ISearchStatisticsProvider searchProvider
                        ? SelfPlaySearchRecord.FromStatistics(searchProvider.LastSearchStatistics)
                        : null;

                    if (selected == null)
                    {
                        terminationReason = SelfPlayTerminationReason.AgentReturnedNoMove;
                        failureMessage = $"{agent.Id} が手を返しませんでした。";
                        break;
                    }

                    if (!Contains(legalMoves, selected))
                    {
                        terminationReason = SelfPlayTerminationReason.AgentReturnedIllegalMove;
                        failureMessage = $"{agent.Id} が合法手一覧にない手を返しました: {selected}";
                        break;
                    }

                    if (!rules.TryApplyMove(state, selected, out GameResult result))
                    {
                        terminationReason = SelfPlayTerminationReason.EngineRejectedLegalMove;
                        failureMessage = $"合法手一覧の手が拒否されました: {selected} ({result.RejectionReason})";
                        break;
                    }

                    moves.Add(new SelfPlayMoveRecord(moves.Count + 1, movingPlayer, selected, search));
                    if (selected.IsPass)
                    {
                        passCount++;
                    }
                }

                if (state.IsFinished)
                {
                    terminationReason = state.TerminationReason == GameTerminationReason.Touchdown
                        ? SelfPlayTerminationReason.Touchdown
                        : SelfPlayTerminationReason.FourConsecutivePasses;
                }
                else if (failureMessage == null)
                {
                    failureMessage = $"{MoveLimit}手の上限までに対局が終了しませんでした。";
                }
            }
            catch (Exception exception)
            {
                terminationReason = SelfPlayTerminationReason.Exception;
                failureMessage = $"{exception.GetType().Name}: {exception.Message}";
            }

            IReadOnlyList<SelfPlayMoveRecord> completedMoves = AddFinalOutcomes(moves, state.Status);
            return new SelfPlayMatchRecord(
                seed,
                player1.Id,
                player2.Id,
                completedMoves,
                state.Status,
                terminationReason,
                failureMessage,
                passCount,
                state.Player1Depth,
                state.Player2Depth);
        }

        public SelfPlaySeriesResult RunSeries(
            IRyujinAgent agentA,
            IRyujinAgent agentB,
            int gameCount,
            int firstSeed,
            bool alternateSeats = true)
        {
            if (agentA == null)
            {
                throw new ArgumentNullException(nameof(agentA));
            }

            if (agentB == null)
            {
                throw new ArgumentNullException(nameof(agentB));
            }

            if (gameCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(gameCount));
            }

            var records = new List<SelfPlayMatchRecord>(gameCount);
            for (int i = 0; i < gameCount; i++)
            {
                bool swap = alternateSeats && (i & 1) == 1;
                IRyujinAgent player1 = swap ? agentB : agentA;
                IRyujinAgent player2 = swap ? agentA : agentB;
                records.Add(RunMatch(player1, player2, unchecked(firstSeed + i)));
            }

            return new SelfPlaySeriesResult(records);
        }

        /// <summary>
        /// 対局ごとに独立したCPUを作り、複数局を並列で実行します。
        /// 結果の並び順とシードはRunSeriesと同じです。
        /// </summary>
        public SelfPlaySeriesResult RunSeriesParallel(
            Func<IRyujinAgent> agentAFactory,
            Func<IRyujinAgent> agentBFactory,
            int gameCount,
            int firstSeed,
            bool alternateSeats = true,
            int maxDegreeOfParallelism = 0)
        {
            if (agentAFactory == null)
            {
                throw new ArgumentNullException(nameof(agentAFactory));
            }

            if (agentBFactory == null)
            {
                throw new ArgumentNullException(nameof(agentBFactory));
            }

            if (gameCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(gameCount));
            }

            if (maxDegreeOfParallelism < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(maxDegreeOfParallelism));
            }

            var records = new SelfPlayMatchRecord[gameCount];
            var options = new ParallelOptions();
            if (maxDegreeOfParallelism > 0)
            {
                options.MaxDegreeOfParallelism = maxDegreeOfParallelism;
            }

            Parallel.For(0, gameCount, options, i =>
            {
                IRyujinAgent agentA = agentAFactory()
                    ?? throw new InvalidOperationException("Player AのCPU生成処理がnullを返しました。");
                IRyujinAgent agentB = agentBFactory()
                    ?? throw new InvalidOperationException("Player BのCPU生成処理がnullを返しました。");
                bool swap = alternateSeats && (i & 1) == 1;
                records[i] = RunMatch(
                    swap ? agentB : agentA,
                    swap ? agentA : agentB,
                    unchecked(firstSeed + i));
            });

            return new SelfPlaySeriesResult(records);
        }

        private static IReadOnlyList<SelfPlayMoveRecord> AddFinalOutcomes(
            IReadOnlyList<SelfPlayMoveRecord> moves,
            GameStatus status)
        {
            bool? winner = status == GameStatus.Player1Won
                ? (bool?)false
                : status == GameStatus.Player2Won ? true : (bool?)null;
            var completed = new List<SelfPlayMoveRecord>(moves.Count);
            foreach (SelfPlayMoveRecord move in moves)
            {
                int? outcome = winner.HasValue
                    ? (winner.Value == move.Player ? 1 : -1)
                    : (int?)null;
                completed.Add(new SelfPlayMoveRecord(
                    move.Ply,
                    move.Player,
                    move.Move,
                    move.Search,
                    outcome));
            }

            return completed;
        }

        private static bool Contains(IReadOnlyList<GameMove> moves, GameMove selected)
        {
            foreach (GameMove move in moves)
            {
                if (move.Equals(selected))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
