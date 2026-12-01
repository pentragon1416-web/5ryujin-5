using System;
using System.Collections.Generic;
using Goryujin.GameCore;

namespace Goryujin.AI
{
    /// <summary>
    /// 各合法手を1手だけ進め、勝利、到達深度、前進度などを順に評価する基準CPUです。
    /// </summary>
    public sealed class GreedyAgent : IRyujinAgent
    {
        public string Id { get; }

        public GreedyAgent(string id = "greedy-v1")
        {
            Id = string.IsNullOrWhiteSpace(id) ? "greedy-v1" : id;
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

            bool player = state.CurrentPlayer;
            var bestMoves = new List<GameMove>();
            MoveScore bestScore = default;
            bool hasBest = false;

            foreach (GameMove move in legalMoves)
            {
                MoveScore score = Evaluate(state, move, rules, player);
                int comparison = hasBest ? score.CompareTo(bestScore) : 1;
                if (comparison > 0)
                {
                    bestScore = score;
                    bestMoves.Clear();
                    bestMoves.Add(move);
                    hasBest = true;
                }
                else if (comparison == 0)
                {
                    bestMoves.Add(move);
                }
            }

            return bestMoves[random.Next(bestMoves.Count)];
        }

        private static MoveScore Evaluate(GameState state, GameMove move, GameRules rules, bool player)
        {
            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result))
            {
                throw new InvalidOperationException($"合法手として渡された手を適用できません: {move} ({result.RejectionReason})");
            }

            int outcome = 0;
            if (result.Winner.HasValue)
            {
                outcome = result.Winner.Value == player ? 1 : -1;
            }

            int officialDepth = player ? next.Player2Depth : next.Player1Depth;
            int forwardDepth = move.IsPass ? -1 : GetForwardDepth(move, rules.ShapeCatalog, player);
            int opponentContacts = move.IsPass
                ? 0
                : CountOpponentContacts(state, move, rules.ShapeCatalog, player);
            int remainingMagnets = CountMagnets(next, player);

            return new MoveScore(outcome, officialDepth, forwardDepth, opponentContacts, remainingMagnets, move.IsPass);
        }

        private static int GetForwardDepth(GameMove move, PieceShapeCatalog catalog, bool player)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            int depth = 0;
            foreach (GridPoint tile in orientation.Tiles)
            {
                int y = tile.Y + move.Y;
                int tileDepth = player ? (GameState.BoardHeight - 1) - y : y;
                depth = Math.Max(depth, tileDepth);
            }

            return depth;
        }

        private static int CountOpponentContacts(
            GameState state,
            GameMove move,
            PieceShapeCatalog catalog,
            bool player)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            int contacts = 0;
            foreach (GridPoint tile in orientation.Tiles)
            {
                int x = tile.X + move.X;
                int y = tile.Y + move.Y;
                contacts += IsOpponent(state, x - 1, y, player) ? 1 : 0;
                contacts += IsOpponent(state, x + 1, y, player) ? 1 : 0;
                contacts += IsOpponent(state, x, y - 1, player) ? 1 : 0;
                contacts += IsOpponent(state, x, y + 1, player) ? 1 : 0;
            }

            return contacts;
        }

        private static bool IsOpponent(GameState state, int x, int y, bool player)
        {
            return state.TryGetCell(x, y, out BoardCell cell) && cell.Player != player;
        }

        private static int CountMagnets(GameState state, bool player)
        {
            int count = 0;
            foreach (MagnetInfo magnet in state.GetMagnets())
            {
                if (magnet.Player == player)
                {
                    count++;
                }
            }

            return count;
        }

        private readonly struct MoveScore : IComparable<MoveScore>
        {
            private readonly int outcome;
            private readonly int officialDepth;
            private readonly int forwardDepth;
            private readonly int opponentContacts;
            private readonly int remainingMagnets;
            private readonly bool pass;

            public MoveScore(
                int outcome,
                int officialDepth,
                int forwardDepth,
                int opponentContacts,
                int remainingMagnets,
                bool pass)
            {
                this.outcome = outcome;
                this.officialDepth = officialDepth;
                this.forwardDepth = forwardDepth;
                this.opponentContacts = opponentContacts;
                this.remainingMagnets = remainingMagnets;
                this.pass = pass;
            }

            public int CompareTo(MoveScore other)
            {
                int comparison = outcome.CompareTo(other.outcome);
                if (comparison != 0) return comparison;

                comparison = officialDepth.CompareTo(other.officialDepth);
                if (comparison != 0) return comparison;

                comparison = forwardDepth.CompareTo(other.forwardDepth);
                if (comparison != 0) return comparison;

                comparison = opponentContacts.CompareTo(other.opponentContacts);
                if (comparison != 0) return comparison;

                comparison = remainingMagnets.CompareTo(other.remainingMagnets);
                if (comparison != 0) return comparison;

                return other.pass.CompareTo(pass);
            }
        }
    }
}
