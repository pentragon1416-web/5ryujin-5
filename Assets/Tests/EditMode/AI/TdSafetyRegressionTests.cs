using System;
using System.Collections.Generic;
using System.Linq;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.Tests
{
    public sealed class TdSafetyRegressionTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void IntermediateTouchdown_DoesNotUnblockOpponentVictory(bool useArrivalEvaluation)
        {
            var rules = new GameRules();
            GameState state = Replay(false, rules);
            GameMove unsafeTd = Place(PieceType.td, 1, 23, 3);
            Assert.That(AllowsImmediateOpponentWin(state, unsafeTd, rules), Is.True);
            var agent = new MctsAgent(64, 0, 16, evaluator: new BiasedEvaluator(unsafeTd), allowVoluntaryPass: false, useArrivalEvaluation: useArrivalEvaluation);
            GameMove selected = agent.SelectMove(state, rules.GetLegalMoves(state), rules, new DeterministicRandom(42));
            Assert.That(selected.IsPass, Is.False, "Continue placement when a safe placement exists.");
            Assert.That(AllowsImmediateOpponentWin(state, selected, rules), Is.False);
            Assert.That(agent.LastSearchStatistics.Moves.Single(x => x.Move.Equals(unsafeTd)).Visits, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void IntermediateTouchdown_AllowsPassWhenItIsTheOnlyEscape(bool useArrivalEvaluation)
        {
            var rules = new GameRules();
            GameState state = Replay(true, rules);
            GameMove unsafeTd = Place(PieceType.td, 0, 17, 27);
            var legal = rules.GetLegalMoves(state);
            Assert.That(legal.Count, Is.EqualTo(2));
            Assert.That(AllowsImmediateOpponentWin(state, unsafeTd, rules), Is.True);
            Assert.That(AllowsImmediateOpponentWin(state, GameMove.Pass(), rules), Is.False);
            var agent = new MctsAgent(64, 0, 16, evaluator: new BiasedEvaluator(unsafeTd), allowVoluntaryPass: false, useArrivalEvaluation: useArrivalEvaluation);
            GameMove selected = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            Assert.That(selected.IsPass, Is.True);
            Assert.That(agent.LastSearchStatistics.Moves.Single(x => x.Move.Equals(unsafeTd)).Visits, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void WinningTouchdown_RemainsHigherPriorityThanDefensiveChecks(bool useArrivalEvaluation)
        {
            var rules = new GameRules();
            GameState state = Replay(false, rules);
            Assert.That(rules.TryApplyMove(state, Place(PieceType.td, 1, 23, 3), out _), Is.True);
            bool player = state.CurrentPlayer;
            var agent = new MctsAgent(64, 0, 16, evaluator: new BiasedEvaluator(GameMove.Pass()), allowVoluntaryPass: false, useArrivalEvaluation: useArrivalEvaluation);
            var selected = agent.SelectMove(state, rules.GetLegalMoves(state), rules, new DeterministicRandom(42));
            Assert.That(rules.TryApplyMove(state, selected, out GameResult result), Is.True);
            Assert.That(result.Winner, Is.EqualTo(player));
            Assert.That(result.TerminationReason, Is.EqualTo(GameTerminationReason.Touchdown));
        }

        private static bool AllowsImmediateOpponentWin(GameState state, GameMove move, GameRules rules)
        {
            bool opponent = !state.CurrentPlayer;
            var next = state.Clone();
            Assert.That(rules.TryApplyMove(next, move, out GameResult result), Is.True);
            if (next.IsFinished) return result.Winner == opponent;
            foreach (var response in rules.GetLegalMoves(next))
            {
                var reply = next.Clone();
                Assert.That(rules.TryApplyMove(reply, response, out GameResult responseResult), Is.True);
                if (responseResult.Winner == opponent) return true;
            }
            return false;
        }

        private static GameMove Place(PieceType type, int orientation, int x, int y) => GameMove.Place(type, orientation, x, y);

        private static GameState Replay(bool passOnly, GameRules rules)
        {
            // Legal moves from saved CPU self-play; no external artifacts are required.
            var moves = passOnly ? new[]
            {
                Place(PieceType.P, 2, 29, 1),
                Place(PieceType.P, 4, 30, 28),
                Place(PieceType.N, 0, 30, 4),
                Place(PieceType.I, 0, 30, 24),
                Place(PieceType.I, 0, 30, 9),
                Place(PieceType.I, 0, 30, 19),
                Place(PieceType.N, 6, 30, 14),
                Place(PieceType.L, 5, 31, 15),
                Place(PieceType.I, 0, 29, 18),
                Place(PieceType.I, 1, 36, 15),
                Place(PieceType.I, 0, 29, 23),
                Place(PieceType.I, 1, 41, 15),
                Place(PieceType.W, 2, 28, 27),
                Place(PieceType.P, 0, 23, 28),
                Place(PieceType.W, 3, 25, 27),
                Place(PieceType.I, 0, 23, 24),
                Place(PieceType.I, 0, 24, 23),
                Place(PieceType.X, 0, 45, 15),
                Place(PieceType.I, 0, 24, 18),
                Place(PieceType.X, 0, 45, 12),
                Place(PieceType.L, 0, 24, 13),
                Place(PieceType.X, 0, 45, 9),
                Place(PieceType.L, 2, 27, 11),
                Place(PieceType.X, 0, 45, 6),
                Place(PieceType.L, 1, 26, 7),
                Place(PieceType.X, 0, 45, 3),
                Place(PieceType.P, 1, 43, 0),
                Place(PieceType.Y, 0, 48, 3),
                Place(PieceType.L, 0, 22, 8),
                Place(PieceType.Y, 2, 48, 6),
                Place(PieceType.L, 2, 22, 13),
                Place(PieceType.Y, 0, 51, 6),
                Place(PieceType.X, 0, 19, 14),
                Place(PieceType.Y, 2, 51, 1),
                Place(PieceType.P, 1, 56, 0),
                Place(PieceType.Y, 6, 54, 1),
                Place(PieceType.X, 0, 19, 17),
                Place(PieceType.N, 2, 22, 20),
                Place(PieceType.X, 0, 19, 20),
                Place(PieceType.N, 4, 22, 15),
                Place(PieceType.X, 0, 19, 23),
                Place(PieceType.N, 0, 55, 5),
                Place(PieceType.X, 0, 19, 26),
                Place(PieceType.N, 2, 55, 10),
                Place(PieceType.Y, 1, 19, 29),
                Place(PieceType.P, 0, 14, 28),
                Place(PieceType.P, 1, 1, 0),
                Place(PieceType.N, 2, 13, 25),
                Place(PieceType.N, 7, 5, 0),
                Place(PieceType.L, 0, 13, 20),
                Place(PieceType.N, 7, 9, 1),
                Place(PieceType.L, 4, 16, 20),
                Place(PieceType.N, 7, 13, 2),
                Place(PieceType.L, 6, 56, 14),
                Place(PieceType.Z, 0, 16, 2),
                Place(PieceType.L, 4, 59, 16),
                Place(PieceType.Z, 2, 19, 2),
                Place(PieceType.Z, 3, 58, 20),
                Place(PieceType.Z, 0, 22, 2),
                Place(PieceType.Z, 1, 58, 23),
                Place(PieceType.Y, 6, 25, 1),
                Place(PieceType.Z, 3, 58, 26),
                Place(PieceType.Y, 5, 25, 5),
                Place(PieceType.F, 3, 16, 24),
                Place(PieceType.W, 0, 21, 6),
                Place(PieceType.U, 2, 56, 28),
                Place(PieceType.Z, 3, 19, 9),
                Place(PieceType.Z, 1, 54, 26),
                Place(PieceType.Z, 3, 17, 12),
                Place(PieceType.Z, 1, 52, 23),
                Place(PieceType.Y, 6, 16, 15),
                Place(PieceType.W, 1, 50, 20),
                Place(PieceType.Y, 7, 12, 15),
                Place(PieceType.W, 0, 47, 20),
                Place(PieceType.W, 0, 9, 16),
                Place(PieceType.W, 3, 47, 23),
                Place(PieceType.W, 2, 7, 19),
                Place(PieceType.W, 1, 50, 25),
                Place(PieceType.T, 0, 4, 19),
                Place(PieceType.W, 2, 50, 28),
                Place(PieceType.T, 0, 1, 19),
                Place(PieceType.F, 4, 47, 28),
                Place(PieceType.T, 1, 2, 16),
                Place(PieceType.F, 4, 44, 27),
                Place(PieceType.T, 0, 5, 15),
                Place(PieceType.T, 3, 43, 24),
                Place(PieceType.T, 1, 6, 12),
                Place(PieceType.T, 3, 43, 21),
                Place(PieceType.V, 0, 6, 9),
                Place(PieceType.T, 3, 43, 18),
                Place(PieceType.V, 1, 9, 9),
                Place(PieceType.T, 1, 40, 18),
                Place(PieceType.V, 3, 11, 12),
                Place(PieceType.T, 3, 38, 21),
                Place(PieceType.P, 1, 32, 0),
                Place(PieceType.F, 4, 35, 20),
                Place(PieceType.V, 1, 35, 1),
                Place(PieceType.P, 0, 32, 28),
                Place(PieceType.V, 2, 35, 4),
                Place(PieceType.F, 7, 33, 25),
                Place(PieceType.U, 3, 33, 6),
                Place(PieceType.V, 1, 36, 26),
                Place(PieceType.U, 1, 34, 8),
                Place(PieceType.U, 2, 38, 28),
                Place(PieceType.U, 3, 33, 10),
                Place(PieceType.P, 0, 41, 28),
                Place(PieceType.F, 6, 35, 12),
                Place(PieceType.V, 0, 24, 12),
                Place(PieceType.F, 0, 38, 11),
                Place(PieceType.V, 0, 40, 26),
                Place(PieceType.F, 0, 41, 10),
                Place(PieceType.U, 3, 33, 19),
                Place(PieceType.F, 1, 41, 7),
            } : new[]
            {
                Place(PieceType.P, 6, 29, 1),
                Place(PieceType.P, 0, 29, 28),
                Place(PieceType.I, 0, 29, 5),
                Place(PieceType.L, 5, 30, 25),
                Place(PieceType.I, 0, 29, 10),
                Place(PieceType.I, 1, 35, 25),
                Place(PieceType.I, 0, 29, 15),
                Place(PieceType.I, 1, 40, 25),
                Place(PieceType.I, 0, 29, 20),
                Place(PieceType.I, 1, 45, 25),
                Place(PieceType.N, 4, 28, 24),
                Place(PieceType.P, 0, 26, 28),
                Place(PieceType.P, 1, 1, 0),
                Place(PieceType.I, 0, 26, 24),
                Place(PieceType.I, 1, 5, 0),
                Place(PieceType.I, 0, 26, 19),
                Place(PieceType.L, 1, 10, 0),
                Place(PieceType.X, 0, 26, 15),
                Place(PieceType.L, 2, 11, 4),
                Place(PieceType.X, 0, 26, 12),
                Place(PieceType.L, 0, 8, 6),
                Place(PieceType.X, 0, 26, 9),
                Place(PieceType.L, 2, 8, 11),
                Place(PieceType.X, 0, 26, 6),
                Place(PieceType.L, 0, 5, 13),
                Place(PieceType.X, 0, 26, 3),
                Place(PieceType.X, 0, 5, 17),
            };
            var state = new GameState();
            foreach (var move in moves) Assert.That(rules.TryApplyMove(state, move, out _), Is.True);
            return state;
        }

        private sealed class BiasedEvaluator : IPolicyValueEvaluator
        {
            readonly GameMove preferred;
            public string Id => "td-regression-biased";
            public BiasedEvaluator(GameMove preferred) { this.preferred = preferred; }
            public PolicyValuePrediction Predict(GameState state, IReadOnlyList<GameMove> legalMoves, PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(0d, legalMoves.Select(m => m.Equals(preferred) ? 1d : 0d).ToArray());
            }
        }
    }
}
