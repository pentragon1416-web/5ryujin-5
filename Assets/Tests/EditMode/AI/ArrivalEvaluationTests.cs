using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.Tests
{
    public sealed class ArrivalEvaluationTests
    {
        [Test]
        public void EvaluationIsFiniteAndChangesSignWithPlayer()
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            var evaluator = new ArrivalPositionEvaluator(rules);
            double first = evaluator.Evaluate(state, false);
            double second = evaluator.Evaluate(state, true);
            Assert.That(double.IsNaN(first) || double.IsInfinity(first), Is.False);
            Assert.That(first, Is.InRange(-0.95d, 0.95d));
            Assert.That(first, Is.EqualTo(-second).Within(1e-12d));
            Assert.That(state.MoveCount, Is.EqualTo(2));
            Assert.That(state.OccupiedCellCount, Is.EqualTo(10));
        }

        [Test]
        public void UnreachableAndTerminalPositionsHaveDefinedValues()
        {
            var state = new GameState();
            var rules = new GameRules();
            var evaluator = new ArrivalPositionEvaluator(rules);
            var stocks = (int[,])typeof(GameState).GetField("remainingPieces", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state);
            stocks[0, (int)PieceType.P] = 0;
            Assert.That(evaluator.Evaluate(state, false), Is.EqualTo(-0.95d));
            stocks[1, (int)PieceType.P] = 0;
            Assert.That(evaluator.Evaluate(state, false), Is.Zero);
            for (int i = 0; i < 4; i++) Assert.That(rules.TryApplyMove(state, GameMove.Pass(), out _), Is.True);
            Assert.That(evaluator.Evaluate(state, false), Is.EqualTo(-1d));
            Assert.That(evaluator.Evaluate(state, true), Is.EqualTo(1d));
        }

        [Test]
        public void ContestedGoalsRemainFiniteAndUseDistanceInsteadOfDepthFallback()
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            var analysis = new ArrivalMapCalculator(rules).CalculateWithInterference(state);
            Assert.That(Enumerable.Range(0, GameState.BoardWidth)
                .Min(x => analysis.FirstArrival.Player1.GetDistance(x, GameState.BoardHeight - 1)),
                Is.LessThan(PlayerArrivalMap.Unreachable));
            Assert.That(Enumerable.Range(0, GameState.BoardWidth)
                .Min(x => analysis.WithInterference.Player1.GetDistance(x, GameState.BoardHeight - 1)),
                Is.LessThan(PlayerArrivalMap.Unreachable));
            Assert.That(Enumerable.Range(0, GameState.BoardWidth)
                .Min(x => analysis.WithInterference.Player2.GetDistance(x, 0)),
                Is.LessThan(PlayerArrivalMap.Unreachable));

            // 盤面と先着範囲を変えず、正式到達深度だけを変える。
            // 相手の先着範囲だけでは到達不能にならず、深度による代替評価へ逃げない。
            var evaluator = new ArrivalPositionEvaluator(rules);
            double before = evaluator.Evaluate(state, false);
            GameState deeper = state.Clone();
            typeof(GameState).GetProperty("Player1ReachY").SetValue(deeper, 10);
            double after = evaluator.Evaluate(deeper, false);
            Assert.That(after, Is.EqualTo(before).Within(1e-12d));
        }

        [Test]
        public void EqualPolicyAndOneIterationPreferBetterArrivalResult()
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            GameMove[] moves = rules.GetLegalMoves(state).Where(m =>
                !m.IsPass && m.PieceType != PieceType.P && m.PieceType != PieceType.td).ToArray();
            var evaluation = new ArrivalPositionEvaluator(rules);
            var values = moves.Select(move =>
            {
                var next = state.Clone();
                Assert.That(rules.TryApplyMove(next, move, out _), Is.True);
                rules.ShapeCatalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation shape);
                GridPoint tile = shape.Tiles[0];
                next.TryGetCell(tile.X + move.X, tile.Y + move.Y, out BoardCell cell);
                return new { Move = move, Value = evaluation.Evaluate(next, state.CurrentPlayer),
                    Continuable = rules.HasNormalContinuation(next, state.CurrentPlayer, cell.DragonId) };
            }).Where(item => item.Continuable).OrderBy(item => item.Value).ToArray();
            Assert.That(values.Length, Is.GreaterThan(1));
            var worst = values.First();
            var best = values.Last();
            Assert.That(best.Value, Is.GreaterThan(worst.Value + 1e-6d));
            var candidates = new[] { worst.Move, best.Move };
            var agent = new MctsAgent(1, 0, 2, evaluator: new EqualEvaluator(), useArrivalEvaluation: true);
            GameMove selected = agent.SelectMove(state, candidates, rules, new DeterministicRandom(10));
            Assert.That(selected, Is.EqualTo(best.Move));
            Assert.That(agent.LastArrivalEvaluationCount, Is.EqualTo(2));
            Assert.That(agent.LastSearchStatistics.CompletedIterations, Is.EqualTo(1));
            Assert.That(state.MoveCount, Is.EqualTo(2));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void BothSearchModesUseArrivalOncePerRootCandidate(bool useModel)
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            var agent = new MctsAgent(16, 1, 4, evaluator: useModel ? new EqualEvaluator() : null,
                allowVoluntaryPass: false, useArrivalEvaluation: true);
            IReadOnlyList<GameMove> legal = rules.GetLegalMoves(state);
            GameMove selected = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            Assert.That(legal.Contains(selected), Is.True);
            Assert.That(agent.LastArrivalEvaluationCount, Is.InRange(2, 4));
            Assert.That(agent.LastSearchStatistics.CompletedIterations, Is.EqualTo(16));
            int count = agent.LastArrivalEvaluationCount;
            GameMove repeated = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            Assert.That(repeated, Is.EqualTo(selected));
            Assert.That(agent.LastArrivalEvaluationCount, Is.EqualTo(count), "Reset the count for each decision.");
        }

        [Test]
        public void ForcedFourPassVictoryRemainsFirstPriority()
        {
            var state = new GameState();
            var rules = new GameRules();
            for (int i = 0; i < 3; i++) Assert.That(rules.TryApplyMove(state, GameMove.Pass(), out _), Is.True);
            var agent = new MctsAgent(4, 0, 4, evaluator: new EqualEvaluator(), useArrivalEvaluation: true);
            GameMove selected = agent.SelectMove(state, rules.GetLegalMoves(state), rules, new DeterministicRandom(42));
            Assert.That(selected.IsPass, Is.True);
            Assert.That(rules.TryApplyMove(state, selected, out GameResult result), Is.True);
            Assert.That(result.Winner, Is.True);
        }

        [Test]
        public void BaselineUsesRawGoalDistancesWhileKeepingTheSameTerritoryEvaluation()
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            GameMove move = rules.GetLegalMoves(state).First(m => !m.IsPass && m.PieceType == PieceType.I);
            Assert.That(rules.TryApplyMove(state, move, out _), Is.True);
            var maps = new ArrivalMapCalculator(rules).CalculateWithInterference(state);
            Func<ArrivalMap, double> race = map =>
            {
                int first = Enumerable.Range(0, GameState.BoardWidth).Min(x => map.Player1.GetDistance(x, 29));
                int second = Enumerable.Range(0, GameState.BoardWidth).Min(x => map.Player2.GetDistance(x, 0));
                Assert.That(first, Is.LessThan(PlayerArrivalMap.Unreachable));
                Assert.That(second, Is.LessThan(PlayerArrivalMap.Unreachable));
                return (second - first) / (double)Math.Max(1, second + first);
            };
            double expected = 0.7d * (race(maps.WithInterference) - race(maps.FirstArrival));
            double baseline = new ArrivalPositionEvaluator(rules, false).Evaluate(state, false);
            double weighted = new ArrivalPositionEvaluator(rules, true).Evaluate(state, false);
            Assert.That(Math.Abs(expected), Is.GreaterThan(1e-6d));
            Assert.That(weighted - baseline, Is.EqualTo(expected).Within(1e-12d));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void InterferenceSwitchKeepsArrivalEvaluationEnabled(bool useInterference)
        {
            var rules = new GameRules();
            GameState state = Opening(rules);
            var agent = new MctsAgent(1, 0, 2, evaluator: new EqualEvaluator(),
                useArrivalEvaluation: true, useArrivalInterference: useInterference);
            var legal = rules.GetLegalMoves(state);
            var selected = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            Assert.That(legal.Contains(selected), Is.True);
            Assert.That(agent.UseArrivalEvaluation, Is.True);
            Assert.That(agent.UseArrivalInterference, Is.EqualTo(useInterference));
            Assert.That(agent.LastArrivalEvaluationCount, Is.EqualTo(2));
            Assert.That(agent.Id, Does.Contain(useInterference ? "arrival-v3" : "arrival-base-v1"));
        }

        [Test]
        public void DisabledEvaluationKeepsLegacyMode()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(2, 0, 2);
            agent.SelectMove(state, rules.GetLegalMoves(state), rules, new DeterministicRandom(42));
            Assert.That(agent.UseArrivalEvaluation, Is.False);
            Assert.That(agent.LastArrivalEvaluationCount, Is.Zero);
            Assert.That(agent.Id, Is.EqualTo("mcts-v1-i2-d0-c2"));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ModelComparisonUsesInterferenceWithAndWithoutModel(bool hasModel)
        {
            var settings = new ModelEvaluationSettings(2, 42, 1, 0, 2, 1, 0.55d);
            var create = typeof(ModelEvaluationRunner).GetMethod("CreateAgent",
                BindingFlags.Static | BindingFlags.NonPublic);
            foreach (string id in new[] { ModelEvaluationRunner.CandidateAgentId, ModelEvaluationRunner.IncumbentAgentId })
            {
                var agent = (MctsAgent)create.Invoke(null,
                    new object[] { hasModel ? new EqualEvaluator() : null, settings, id });
                Assert.That(agent.UseArrivalEvaluation, Is.True);
                Assert.That(agent.UseArrivalInterference, Is.True);
                // The fixed IDs are used to count wins; enabling arrival must preserve them.
                Assert.That(agent.Id, Is.EqualTo(id));
                var rules = new GameRules();
                var state = Opening(rules);
                var legal = rules.GetLegalMoves(state);
                var move = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
                Assert.That(legal.Contains(move), Is.True);
                Assert.That(agent.LastArrivalEvaluationCount, Is.EqualTo(2));
            }
        }

        [Test]
        public void ContinuationPathDistinguishesReportedXFromOpenRoute()
        {
            var rules = new GameRules();
            var state = ReportedXPosition(rules);
            var method = typeof(MctsAgent).GetMethod("HasForwardContinuationPath", BindingFlags.Static | BindingFlags.NonPublic);
            var blocked = GameMove.Place(PieceType.X, 0, 31, 17);
            var open = GameMove.Place(PieceType.F, 3, 30, 17);
            Assert.That(rules.GetLegalMoves(state).Contains(blocked), Is.True);
            Assert.That(rules.GetLegalMoves(state).Contains(open), Is.True);
            var after = state.Clone();
            Assert.That(rules.TryApplyMove(after, blocked, out _), Is.True);
            Assert.That(rules.HasNormalContinuation(after, true, 1), Is.True,
                "The old one-piece check cannot detect this dead end.");
            Assert.That((bool)method.Invoke(null, new object[] { state, blocked, rules }), Is.False);
            Assert.That((bool)method.Invoke(null, new object[] { state, open, rules }), Is.True);
            Assert.That(state.MoveCount, Is.EqualTo(17));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void StrongXRecommendationDoesNotHideContinuableRoute(bool arrival)
        {
            var rules = new GameRules();
            var state = ReportedXPosition(rules);
            var agent = new MctsAgent(256, 0, 24, evaluator: new XBiasedEvaluator(), useArrivalEvaluation: arrival);
            var legal = rules.GetLegalMoves(state);
            var move = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            Assert.That(legal.Contains(move), Is.True);
            Assert.That(move, Is.Not.EqualTo(GameMove.Place(PieceType.X, 0, 31, 17)));
            var method = typeof(MctsAgent).GetMethod("HasForwardContinuationPath", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That((bool)method.Invoke(null, new object[] { state, move, rules }), Is.True);
        }

        private sealed class XBiasedEvaluator : IPolicyValueEvaluator
        {
            public string Id => "x-biased-regression";
            public PolicyValuePrediction Predict(GameState state, IReadOnlyList<GameMove> moves, PieceShapeCatalog catalog)
                => new PolicyValuePrediction(0d, moves.Select(m => m.Equals(GameMove.Place(PieceType.X, 0, 31, 17)) ? 0.9d
                    : m.Equals(GameMove.Place(PieceType.F, 3, 30, 17)) ? 0.1d : 0.00001d).ToArray());
        }

        private static GameState ReportedXPosition(GameRules rules)
        {
            var state = new GameState();
            string[] steps = { "P,180,0,30,1", "P,0,0,27,28", "X,0,0,30,4", "I,0,0,27,24",
                "I,0,0,30,8", "I,0,0,27,19", "W,270,0,31,12", "I,0,0,27,14", "P,180,0,27,1",
                "I,0,0,27,9", "T,0,0,27,4", "P,0,0,31,28", "V,0,0,24,6", "I,0,0,31,24",
                "L,0,1,34,14", "X,0,0,31,20", "Y,0,1,34,19" };
            foreach (string step in steps)
            {
                string[] fields = step.Split(',');
                var type = (PieceType)Enum.Parse(typeof(PieceType), fields[0]);
                int orientation = rules.ShapeCatalog.GetOrientationIndex(type, int.Parse(fields[1]), fields[2] == "1");
                Assert.That(rules.TryApplyMove(state, GameMove.Place(type, orientation, int.Parse(fields[3]), int.Parse(fields[4])), out _), Is.True);
            }
            return state;
        }

        private static GameState Opening(GameRules rules)
        {
            var state = new GameState();
            Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 2, 30, 1), out _), Is.True);
            Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 0, 29, 28), out _), Is.True);
            return state;
        }

        [TestCase(false, false)]
        [TestCase(true, false)]
        [TestCase(false, true)]
        [TestCase(true, true)]
        public void IntermediateTouchdownIsDiscountedWhenSameDragonCanAdvance(bool arrival, bool hasModel)
        {
            var rules = new GameRules();
            var state = Opening(rules);
            var agent = new MctsAgent(64, hasModel ? 0 : 6, 12,
                evaluator: hasModel ? new EqualEvaluator() : null, useArrivalEvaluation: arrival);
            var legal = rules.GetLegalMoves(state);
            var selected = agent.SelectMove(state, legal, rules, new DeterministicRandom(42));
            var discounted = (HashSet<GameMove>)typeof(MctsAgent).GetField("prematureTouchdownMoves",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(agent);
            Assert.That(discounted.Count, Is.GreaterThan(0));
            Assert.That(selected.IsPass, Is.False);
            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.td));
            foreach (GameMove move in discounted)
            {
                Assert.That(legal.Contains(move), Is.True);
                Assert.That(move.PieceType, Is.EqualTo(PieceType.td));
                var after = state.Clone();
                Assert.That(rules.TryApplyMove(after, move, out _), Is.True);
                Assert.That(after.IsFinished, Is.False);
            }
        }

        private sealed class EqualEvaluator : IPolicyValueEvaluator
        {
            public string Id => "equal-policy";
            public PolicyValuePrediction Predict(GameState state, IReadOnlyList<GameMove> legalMoves, PieceShapeCatalog catalog)
                => new PolicyValuePrediction(0d, Enumerable.Repeat(1d, legalMoves.Count).ToArray());
        }
    }
}
