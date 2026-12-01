using System;
using System.Collections.Generic;
using System.Linq;
using Goryujin.GameCore;

namespace Goryujin.AI.OpeningSuite
{
    public sealed class OpeningSuiteMatchRunner
    {
        private readonly GameRules rules;

        public int MoveLimit { get; }

        public OpeningSuiteMatchRunner(
            GameRules rules = null,
            int moveLimit = SelfPlayRunner.DefaultMoveLimit)
        {
            if (moveLimit <= 0) throw new ArgumentOutOfRangeException(nameof(moveLimit));
            this.rules = rules ?? new GameRules();
            MoveLimit = moveLimit;
        }

        public SelfPlayMatchRecord RunMatch(
            OpeningSuiteEntry opening,
            IRyujinAgent player1,
            IRyujinAgent player2,
            int seed)
        {
            if (opening == null) throw new ArgumentNullException(nameof(opening));
            if (player1 == null) throw new ArgumentNullException(nameof(player1));
            if (player2 == null) throw new ArgumentNullException(nameof(player2));

            GameState state = OpeningSuiteStateReplayer.Replay(opening, rules);
            var random = new DeterministicRandom(seed);
            var moves = new List<SelfPlayMoveRecord>(MoveLimit);
            foreach (OpeningMoveData prefix in opening.moves)
            {
                moves.Add(new SelfPlayMoveRecord(
                    prefix.ply,
                    prefix.player,
                    prefix.ToGameMove()));
            }

            int passCount = 0;
            SelfPlayTerminationReason termination = SelfPlayTerminationReason.MoveLimitReached;
            string failure = null;
            try
            {
                while (!state.IsFinished && moves.Count < MoveLimit)
                {
                    IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
                    bool movingPlayer = state.CurrentPlayer;
                    IRyujinAgent agent = movingPlayer ? player2 : player1;
                    GameMove selected = agent.SelectMove(state.Clone(), legalMoves, rules, random);
                    SelfPlaySearchRecord search = CreateSearchRecord(agent);
                    if (selected == null)
                    {
                        termination = SelfPlayTerminationReason.AgentReturnedNoMove;
                        failure = agent.Id + " が手を返しませんでした。";
                        break;
                    }
                    if (!legalMoves.Any(move => move.Equals(selected)))
                    {
                        termination = SelfPlayTerminationReason.AgentReturnedIllegalMove;
                        failure = agent.Id + " が合法手一覧にない手を返しました: " + selected;
                        break;
                    }
                    if (!rules.TryApplyMove(state, selected, out GameResult result))
                    {
                        termination = SelfPlayTerminationReason.EngineRejectedLegalMove;
                        failure = "合法手一覧の手が正式ルールに拒否されました: "
                            + selected + " (" + result.RejectionReason + ")";
                        break;
                    }

                    moves.Add(new SelfPlayMoveRecord(
                        moves.Count + 1,
                        movingPlayer,
                        selected,
                        search));
                    if (selected.IsPass) passCount++;
                    if (search != null && search.CompletedIterations != 64)
                    {
                        termination = SelfPlayTerminationReason.Exception;
                        failure = "探索完了回数が64ではありません: " + search.CompletedIterations;
                        break;
                    }
                }

                if (state.IsFinished)
                {
                    termination = state.TerminationReason == GameTerminationReason.Touchdown
                        ? SelfPlayTerminationReason.Touchdown
                        : SelfPlayTerminationReason.FourConsecutivePasses;
                }
                else if (failure == null)
                {
                    failure = MoveLimit + "手までに対局が終了しませんでした。";
                }
            }
            catch (Exception exception) when (!(exception is OutOfMemoryException))
            {
                termination = SelfPlayTerminationReason.Exception;
                failure = exception.GetType().Name + ": " + exception.Message;
            }

            IReadOnlyList<SelfPlayMoveRecord> completed = AddFinalOutcomes(moves, state.Status);
            return new SelfPlayMatchRecord(
                seed,
                player1.Id,
                player2.Id,
                completed,
                state.Status,
                termination,
                failure,
                passCount,
                state.Player1Depth,
                state.Player2Depth);
        }

        private static SelfPlaySearchRecord CreateSearchRecord(IRyujinAgent agent)
        {
            if (!(agent is ISearchStatisticsProvider provider)
                || provider.LastSearchStatistics == null)
            {
                return null;
            }

            MctsSearchStatistics stats = provider.LastSearchStatistics;
            return new SelfPlaySearchRecord(
                stats.CompletedIterations,
                stats.Moves.Select(item =>
                    new SelfPlayPolicyEntry(item.Move, item.Visits, item.MeanValue)));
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
    }
}
