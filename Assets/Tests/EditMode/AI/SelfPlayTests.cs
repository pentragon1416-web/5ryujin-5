using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Collections.Generic;
using System;
using System.Text;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.Tests
{
    public sealed class SelfPlayTests
    {
        [Test]
        public void RandomAgent_MatchUsesOnlyLegalMovesAndFinishes()
        {
            var runner = new SelfPlayRunner();
            SelfPlayMatchRecord record = runner.RunMatch(new RandomAgent(), new RandomAgent(), 12345);

            Assert.That(record.IsValid, Is.True, record.FailureMessage);
            Assert.That(record.Moves.Count, Is.GreaterThan(0));
            Assert.That(record.Moves.Count, Is.LessThanOrEqualTo(SelfPlayRunner.DefaultMoveLimit));
            AssertReplayMatchesRecord(record);
        }

        [Test]
        public void SameSeedAndAgents_ProduceIdenticalRecord()
        {
            var runner = new SelfPlayRunner();
            var random = new RandomAgent();

            SelfPlaySeriesResult first = new SelfPlaySeriesResult(new[]
            {
                runner.RunMatch(random, random, 987654),
            });
            SelfPlaySeriesResult second = new SelfPlaySeriesResult(new[]
            {
                runner.RunMatch(random, random, 987654),
            });

            Assert.That(Write(first), Is.EqualTo(Write(second)));
        }

        [Test]
        public void RandomSeries_ManyMatchesFinishWithoutInvalidMovesOrExceptions()
        {
            var runner = new SelfPlayRunner();
            SelfPlaySeriesResult result = runner.RunSeries(
                new RandomAgent("random-a"),
                new RandomAgent("random-b"),
                20,
                2000);

            Assert.That(result.GameCount, Is.EqualTo(20));
            Assert.That(result.CompletedCount, Is.EqualTo(20));
            Assert.That(result.FailureCount, Is.Zero);
            Assert.That(result.Matches.All(match => match.IsValid), Is.True);
            Assert.That(result.Matches.All(match => match.Moves.Count <= SelfPlayRunner.DefaultMoveLimit), Is.True);
            Assert.That(result.Player1Wins + result.Player2Wins, Is.EqualTo(20));
            Assert.That(
                result.GetTerminationCount(SelfPlayTerminationReason.Touchdown)
                + result.GetTerminationCount(SelfPlayTerminationReason.FourConsecutivePasses),
                Is.EqualTo(20));

            foreach (SelfPlayMatchRecord match in result.Matches)
            {
                AssertReplayMatchesRecord(match);
            }
        }

        [Test]
        public void GreedyAgent_SelectsApplicablePlacementInsteadOfInitialPass()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new GreedyAgent();

            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));

            Assert.That(selected.IsPass, Is.False);
            Assert.That(rules.TryApplyMove(state, selected, out GameResult result), Is.True, result.RejectionReason.ToString());
        }

        [Test]
        public void MctsAgent_CompletesRequestedSearchAndReturnsLegalMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(iterationCount: 12, rolloutDepth: 2, candidateLimit: 6);
            var legalMoves = rules.GetLegalMoves(state);

            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(42));

            Assert.That(legalMoves.Contains(selected), Is.True);
            Assert.That(agent.LastSearchStatistics, Is.Not.Null);
            Assert.That(agent.LastSearchStatistics.CompletedIterations, Is.EqualTo(12));
            Assert.That(agent.LastSearchStatistics.Moves.Sum(move => move.Visits), Is.EqualTo(12));
            Assert.That(agent.TotalSearchCount, Is.EqualTo(1));
            Assert.That(agent.TotalCompletedIterations, Is.EqualTo(12));
        }

        [Test]
        public void MctsAgent_CanSuppressVoluntaryPassForTraining()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(
                iterationCount: 8,
                rolloutDepth: 0,
                candidateLimit: 4,
                evaluator: new PassBiasedEvaluator(),
                allowVoluntaryPass: false);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);

            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(42));

            Assert.That(legalMoves.Any(move => move.IsPass), Is.True);
            Assert.That(legalMoves.Any(move => !move.IsPass), Is.True);
            Assert.That(selected.IsPass, Is.False);
            Assert.That(
                agent.LastSearchStatistics.Moves.Single(move => move.Move.IsPass).Visits,
                Is.Zero);
        }

        [Test]
        public void MctsAgent_TakesImmediateFourPassWin()
        {
            var state = new GameState();
            var rules = new GameRules();
            ApplyPass(state, rules);
            ApplyPass(state, rules);
            ApplyPass(state, rules);
            Assert.That(state.CurrentPlayer, Is.True);

            var agent = new MctsAgent(iterationCount: 4, rolloutDepth: 0, candidateLimit: 4);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));

            Assert.That(selected.IsPass, Is.True);
            Assert.That(rules.TryApplyMove(state, selected, out GameResult result), Is.True);
            Assert.That(result.Winner, Is.True);
        }

        [Test]
        public void MctsAgent_RejectsPassThatAllowsImmediateOpponentWin()
        {
            var state = new GameState();
            var rules = new GameRules();
            ApplyPass(state, rules);
            ApplyPass(state, rules);
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.ConsecutivePasses, Is.EqualTo(2));

            var agent = new MctsAgent(
                iterationCount: 8,
                rolloutDepth: 0,
                candidateLimit: 8,
                evaluator: new PassBiasedEvaluator());
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));

            Assert.That(selected.IsPass, Is.False);
        }

        [Test]
        public void MctsAgent_NeverUsesIntermediateTouchdownWhileNormalMoveExists()
        {
            var state = new GameState();
            var rules = new GameRules();
            int player1Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 180, false);
            int player2Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 0, false);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player1Orientation, 26, 1), out _),
                Is.True);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player2Orientation, 14, 28), out _),
                Is.True);

            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Any(move => move.PieceType == PieceType.td), Is.True);
            Assert.That(
                legalMoves.Any(move => !move.IsPass && move.PieceType != PieceType.td),
                Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TouchdownBiasedEvaluator());
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(42));

            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.td));
            Assert.That(selected.IsPass, Is.False);
        }

        [Test]
        public void MctsAgent_PrefersExtendingDragonOverIntermediateTouchdown()
        {
            var state = new GameState();
            var rules = new GameRules();
            int player1Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 180, false);
            int player2Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 0, false);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player1Orientation, 26, 1), out _),
                Is.True);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player2Orientation, 14, 28), out _),
                Is.True);

            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Any(move => move.PieceType == PieceType.td), Is.True);
            Assert.That(
                legalMoves.Any(move => !move.IsPass && move.PieceType != PieceType.td),
                Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 1,
                evaluator: new TouchdownBiasedEvaluator());
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(42));

            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.td));
            Assert.That(selected.IsPass, Is.False);
        }

        [Test]
        public void MctsAgent_RejectsDeadEndMoveWhenDragonCanKeepGrowing()
        {
            var state = new GameState();
            var rules = new GameRules();
            int player1Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 180, false);
            int player2Orientation = rules.ShapeCatalog.GetOrientationIndex(PieceType.P, 0, false);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player1Orientation, 26, 1), out _),
                Is.True);
            Assert.That(
                rules.TryApplyMove(state, GameMove.Place(PieceType.P, player2Orientation, 14, 28), out _),
                Is.True);

            GameMove deadEndMove = GameMove.Place(PieceType.P, 1, 21, 0);
            Assert.That(rules.GetLegalMoves(state).Contains(deadEndMove), Is.True);
            Assert.That(KeepsPlacedDragonContinuable(state, deadEndMove, rules), Is.False);

            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            var agent = new MctsAgent(
                iterationCount: 32,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(deadEndMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(12345));

            Assert.That(selected, Is.Not.EqualTo(deadEndMove));
            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.td));
            Assert.That(KeepsPlacedDragonContinuable(state, selected, rules), Is.True);
        }

        [Test]
        public void MctsAgent_AvoidsMoveOpponentCanCrushInOneReply()
        {
            var state = new GameState();
            var rules = new GameRules();
            GameMove[] fixture =
            {
                Place(PieceType.P, 1, 29, 0),
                Place(PieceType.P, 0, 29, 28),
                Place(PieceType.L, 4, 32, 1),
                Place(PieceType.I, 0, 29, 24),
                Place(PieceType.I, 0, 32, 6),
                Place(PieceType.I, 0, 29, 19),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crushableMove = Place(PieceType.I, 0, 32, 11);
            Assert.That(rules.GetLegalMoves(state).Contains(crushableMove), Is.True);
            Assert.That(OpponentCanStopPlacedDragon(state, crushableMove, rules), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(crushableMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(12345));

            Assert.That(selected, Is.Not.EqualTo(crushableMove));
            Assert.That(OpponentCanStopPlacedDragon(state, selected, rules), Is.False);
        }

        [Test]
        public void MctsAgent_AvoidsMoveWhoseFrontHeadCanBePushedBack()
        {
            var state = new GameState();
            var rules = new GameRules();
            GameMove[] fixture =
            {
                Place(PieceType.P, 6, 45, 1), Place(PieceType.P, 0, 55, 28),
                Place(PieceType.td, 4, 45, 4), Place(PieceType.td, 2, 55, 25),
                Place(PieceType.P, 6, 36, 1), Place(PieceType.P, 4, 18, 28),
                Place(PieceType.I, 0, 36, 5), Place(PieceType.I, 0, 18, 24),
                Place(PieceType.td, 4, 36, 9), Place(PieceType.td, 6, 18, 20),
                Place(PieceType.P, 2, 48, 1), Place(PieceType.P, 4, 47, 28),
                Place(PieceType.I, 0, 48, 5), Place(PieceType.I, 0, 47, 24),
                Place(PieceType.I, 0, 48, 10), Place(PieceType.I, 0, 47, 19),
                Place(PieceType.td, 4, 48, 14), Place(PieceType.P, 0, 39, 28),
                Place(PieceType.P, 6, 18, 1), Place(PieceType.I, 0, 39, 24),
                Place(PieceType.I, 0, 18, 5), Place(PieceType.I, 0, 39, 19),
                Place(PieceType.I, 0, 18, 10), Place(PieceType.td, 6, 39, 15),
                Place(PieceType.Y, 6, 18, 14), Place(PieceType.P, 4, 14, 28),
                Place(PieceType.N, 4, 17, 18),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove exposedFrontMove = Place(PieceType.Y, 0, 14, 25);
            Assert.That(rules.GetLegalMoves(state).Contains(exposedFrontMove), Is.True);
            Assert.That(OpponentCanPushPlacedDragonFrontBack(state, exposedFrontMove, rules), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(exposedFrontMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(24680));

            Assert.That(selected, Is.Not.EqualTo(exposedFrontMove));
            Assert.That(OpponentCanPushPlacedDragonFrontBack(state, selected, rules), Is.False);
        }

        [Test]
        public void MctsAgent_DoesNotStartSecondDragonWhileLeaderCanSafelyAdvance()
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 1, 12, 0), out _), Is.True);
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 0, 12, 28), out _), Is.True);

            GameMove newDragonMove = rules.GetLegalMoves(state)
                .First(move => !move.IsPass && move.PieceType == PieceType.P);
            int depthBefore = GetUsableFrontDepth(state, state.CurrentPlayer, rules);
            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(newDragonMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(13579));

            Assert.That(selected, Is.Not.EqualTo(newDragonMove));
            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.P));
            GameState afterSelected = rules.Clone(state);
            Assert.That(rules.TryApplyMove(afterSelected, selected, out _), Is.True);
            Assert.That(
                GetUsableFrontDepth(afterSelected, state.CurrentPlayer, rules),
                Is.GreaterThan(depthBefore));
            Assert.That(OpponentCanStopPlacedDragon(state, selected, rules), Is.False);
        }

        [Test]
        public void MctsAgent_PrefersSafeFrontAdvanceOverSafeRearPlacement()
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 1, 12, 0), out _), Is.True);
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 0, 12, 28), out _), Is.True);

            int depthBefore = GetUsableFrontDepth(state, state.CurrentPlayer, rules);
            GameMove rearMove = Place(PieceType.I, 1, 16, 0);
            Assert.That(rules.GetLegalMoves(state).Contains(rearMove), Is.True);
            Assert.That(OpponentCanStopPlacedDragon(state, rearMove, rules), Is.False);
            GameState afterRear = rules.Clone(state);
            Assert.That(rules.TryApplyMove(afterRear, rearMove, out _), Is.True);
            Assert.That(
                GetUsableFrontDepth(afterRear, state.CurrentPlayer, rules),
                Is.EqualTo(depthBefore));

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(rearMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(54321));

            GameState afterSelected = rules.Clone(state);
            Assert.That(rules.TryApplyMove(afterSelected, selected, out _), Is.True);
            Assert.That(selected, Is.Not.EqualTo(rearMove));
            if (selected.PieceType != PieceType.P)
            {
                Assert.That(
                    GetUsableFrontDepth(afterSelected, state.CurrentPlayer, rules),
                    Is.GreaterThan(depthBefore));
                Assert.That(OpponentCanStopPlacedDragon(state, selected, rules), Is.False);
            }
        }

        [Test]
        public void MctsAgent_DoesNotReturnAlongExistingDragonWhenNewDragonIsAvailable()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;

            GameMove[] fixture =
            {
                Place(PieceType.P, catalog.GetOrientationIndex(PieceType.P, 180, false), 30, 1),
                Place(PieceType.P, 4, 30, 28),
                Place(PieceType.X, catalog.GetOrientationIndex(PieceType.X, 0, false), 30, 4),
                Place(PieceType.X, 0, 30, 25),
                Place(PieceType.I, catalog.GetOrientationIndex(PieceType.I, 0, false), 30, 8),
                Place(PieceType.I, 0, 30, 21),
                Place(PieceType.Z, catalog.GetOrientationIndex(PieceType.Z, 270, false), 31, 12),
                Place(PieceType.N, 0, 30, 16),
                Place(PieceType.P, catalog.GetOrientationIndex(PieceType.P, 180, false), 27, 1)
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove returningMove = Place(PieceType.I, 0, 29, 12);
            Assert.That(rules.GetLegalMoves(state).Contains(returningMove), Is.True);
            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(returningMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(20261107));

            Assert.That(selected, Is.Not.EqualTo(returningMove));
            Assert.That(selected.PieceType, Is.EqualTo(PieceType.P));
        }

        [Test]
        public void MctsAgent_DoesNotSpendThirdDragonHeadWhileTwoDragonsCanMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 1, 12, 0), out _), Is.True);
            Assert.That(rules.TryApplyMove(state, Place(PieceType.P, 0, 12, 28), out _), Is.True);

            GameMove secondDragon = rules.GetLegalMoves(state)
                .First(move => !move.IsPass && move.PieceType == PieceType.P);
            Assert.That(rules.TryApplyMove(state, secondDragon, out _), Is.True);
            GameMove opponentMove = rules.GetLegalMoves(state)
                .First(move => !move.IsPass
                    && move.PieceType != PieceType.P
                    && move.PieceType != PieceType.td);
            Assert.That(rules.TryApplyMove(state, opponentMove, out _), Is.True);

            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            GameMove thirdDragon = legalMoves
                .First(move => !move.IsPass && move.PieceType == PieceType.P);
            Assert.That(
                legalMoves.Any(move => !move.IsPass
                    && move.PieceType != PieceType.P
                    && move.PieceType != PieceType.td),
                Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 32,
                evaluator: new TargetMoveEvaluator(thirdDragon),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261108));

            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.P));
        }

        [Test]
        public void MctsAgent_AvoidsMeaninglessAdvanceWithoutSpendingExtraDragonHead()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.X, 0, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.I, 0, 30, 21),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.N, 0, 30, 16),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 0, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.I, 0, 29, 12),
                Human(PieceType.W, 0, false, 24, 6), Place(PieceType.L, 0, 0, 24),
                Human(PieceType.P, 180, true, 2, 1), Place(PieceType.X, 0, 3, 23),
                Human(PieceType.Y, 90, true, 2, 4), Place(PieceType.I, 0, 3, 19),
                Human(PieceType.W, 0, true, 5, 5), Place(PieceType.N, 0, 3, 14),
                Human(PieceType.V, 270, false, 7, 8), Place(PieceType.N, 0, 2, 10),
                Human(PieceType.L, 0, true, 10, 10), Place(PieceType.X, 0, 1, 7),
                Human(PieceType.I, 0, false, 10, 15),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove meaninglessMove = Place(PieceType.L, 1, 28, 8);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(meaninglessMove), Is.True);
            Assert.That(OpponentCanStopPlacedDragon(state, meaninglessMove, rules), Is.True);
            Assert.That(legalMoves.Any(move => move.PieceType == PieceType.P), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(meaninglessMove),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261108));

            Assert.That(selected, Is.Not.EqualTo(meaninglessMove));
            Assert.That(selected.PieceType, Is.Not.EqualTo(PieceType.P));
        }

        [Test]
        public void MctsAgent_PrefersFartherSafeAdvanceOverShallowFrontlineUpdate()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.X, 0, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.I, 0, 30, 21),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.N, 0, 30, 16),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 0, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.I, 0, 29, 12),
                Human(PieceType.L, 0, false, 24, 6), Place(PieceType.L, 0, 0, 24),
                Human(PieceType.P, 180, true, 2, 1), Place(PieceType.X, 0, 3, 23),
                Human(PieceType.Y, 90, true, 2, 4), Place(PieceType.I, 0, 3, 19),
                Human(PieceType.W, 0, true, 5, 5), Place(PieceType.I, 0, 3, 14),
                Human(PieceType.I, 0, false, 6, 9),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove shallowAdvance = Place(PieceType.X, 0, 3, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(shallowAdvance), Is.True);

            var fartherSafeMoves = new HashSet<GameMove>
            {
                Place(PieceType.N, 4, 3, 9),
                Place(PieceType.N, 6, 4, 10),
                Place(PieceType.Y, 0, 3, 10),
                Place(PieceType.Y, 2, 3, 9),
                Place(PieceType.Y, 4, 3, 10),
                Place(PieceType.Y, 6, 3, 9),
            };
            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(shallowAdvance),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(shallowAdvance));
            Assert.That(fartherSafeMoves.Contains(selected), Is.True, selected.ToString());
        }

        [Test]
        public void MctsAgent_PrefersOpenFallbackRouteOverDeeperCrowdedDeadEnd()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.W, 270, false, 31, 12), Place(PieceType.I, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 0, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.I, 0, 29, 10),
                Human(PieceType.L, 0, false, 24, 6), Place(PieceType.I, 0, 0, 24),
                Human(PieceType.P, 180, false, 2, 1), Place(PieceType.I, 0, 0, 19),
                Human(PieceType.Y, 90, true, 2, 4), Place(PieceType.N, 4, 0, 14),
                Human(PieceType.W, 0, true, 5, 5), Place(PieceType.N, 0, 1, 10),
                Human(PieceType.I, 0, false, 6, 9),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedDeadEnd = Place(PieceType.W, 0, 1, 7);
            GameMove openFallback = Place(PieceType.Y, 4, 0, 7);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedDeadEnd), Is.True);
            Assert.That(legalMoves.Contains(openFallback), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedDeadEnd),
                allowVoluntaryPass: false);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.EqualTo(openFallback));
        }

        [Test]
        public void MctsAgent_PrefersOpenContinuationOverModelBiasedNarrowMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.W, 270, false, 31, 12), Place(PieceType.I, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 0, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.I, 0, 29, 10),
                Human(PieceType.L, 0, false, 24, 6), Place(PieceType.I, 0, 0, 24),
                Human(PieceType.P, 180, false, 2, 1), Place(PieceType.I, 0, 0, 19),
                Human(PieceType.Y, 90, true, 2, 4), Place(PieceType.N, 4, 0, 14),
                Human(PieceType.W, 0, true, 5, 5),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove narrowMove = Place(PieceType.N, 0, 1, 10);
            var openMoves = new HashSet<GameMove>
            {
                Place(PieceType.Y, 2, 1, 10),
                Place(PieceType.Y, 6, 1, 10),
                Place(PieceType.Y, 0, 1, 11),
                Place(PieceType.Y, 4, 1, 11),
            };
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(narrowMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(narrowMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(narrowMove));
            Assert.That(openMoves.Contains(selected), Is.True, selected.ToString());
        }

        [Test]
        public void MctsAgent_PlacesSecondDragonAwayFromWallWithHardArrivalEvaluation()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove wallMove = Place(PieceType.P, 0, 0, 28);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(wallMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(wallMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected.PieceType, Is.EqualTo(PieceType.P));
            Assert.That(selected, Is.Not.EqualTo(wallMove));
            PieceOrientation selectedOrientation = catalog
                .GetOrientations(selected.PieceType)[selected.Orientation];
            int minimumWallClearance = selectedOrientation.Tiles
                .Select(tile => Math.Min(
                    selected.X + tile.X,
                    GameState.BoardWidth - 1 - (selected.X + tile.X)))
                .Min();
            Assert.That(minimumWallClearance, Is.GreaterThanOrEqualTo(3), selected.ToString());
        }

        [Test]
        public void MctsAgent_SeparatesSecondDragonFromFirstDragonWithHardArrivalEvaluation()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 0, 27, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 27, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.I, 0, 27, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 27, 14),
                Human(PieceType.P, 180, false, 27, 1),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove closeMove = Place(PieceType.P, 4, 32, 28);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(closeMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(closeMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected.PieceType, Is.EqualTo(PieceType.P));
            Assert.That(selected, Is.Not.EqualTo(closeMove));
            var ownCells = new List<GridPoint>();
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out BoardCell cell)
                        && cell.Player == state.CurrentPlayer)
                    {
                        ownCells.Add(new GridPoint(x, y));
                    }
                }
            }
            PieceOrientation selectedOrientation = catalog
                .GetOrientations(selected.PieceType)[selected.Orientation];
            int minimumOwnClearance = selectedOrientation.Tiles
                .SelectMany(tile => ownCells.Select(ownCell =>
                    Math.Abs(selected.X + tile.X - ownCell.X)
                    + Math.Abs(selected.Y + tile.Y - ownCell.Y)))
                .Min();
            Assert.That(minimumOwnClearance, Is.GreaterThanOrEqualTo(6), selected.ToString());
        }

        [Test]
        public void MctsAgent_SwitchesDragonInsteadOfAdvancingIntoOpponentCrowdingWithHardArrivalEvaluation()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 0, 28),
                Human(PieceType.T, 0, false, 27, 4),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedMove = Place(PieceType.I, 0, 29, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(crowdedMove));
            bool OpponentAt(int x, int y)
            {
                return state.TryGetCell(x, y, out BoardCell cell)
                    && cell.Player != state.CurrentPlayer;
            }
            PieceOrientation selectedOrientation = catalog
                .GetOrientations(selected.PieceType)[selected.Orientation];
            foreach (GridPoint tile in selectedOrientation.Tiles)
            {
                int x = selected.X + tile.X;
                int y = selected.Y + tile.Y;
                Assert.That(OpponentAt(x - 1, y), Is.False, selected.ToString());
                Assert.That(OpponentAt(x + 1, y), Is.False, selected.ToString());
                Assert.That(OpponentAt(x, y - 1), Is.False, selected.ToString());
                Assert.That(OpponentAt(x, y + 1), Is.False, selected.ToString());
            }
        }

        [Test]
        public void MctsAgent_AvoidsFrontMoveThatLeavesOnlyOneCellFromOpponent()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 0, 27, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 27, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.I, 0, 27, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 27, 14),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 4, 45, 28),
                GameMove.Pass(),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedMove = Place(PieceType.F, 1, 27, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(crowdedMove));
            PieceOrientation selectedOrientation = catalog
                .GetOrientations(selected.PieceType)[selected.Orientation];
            int minimumOpponentClearance = selectedOrientation.Tiles
                .SelectMany(tile => Enumerable.Range(0, GameState.BoardWidth)
                    .SelectMany(x => Enumerable.Range(0, GameState.BoardHeight)
                        .Where(y => state.TryGetCell(x, y, out BoardCell cell)
                            && cell.Player != state.CurrentPlayer)
                        .Select(y => Math.Abs(selected.X + tile.X - x)
                            + Math.Abs(selected.Y + tile.Y - y))))
                .Min();
            Assert.That(minimumOpponentClearance, Is.GreaterThanOrEqualTo(3), selected.ToString());
        }

        [Test]
        public void MctsAgent_DoesNotReturnTowardOwnSideAfterTwoDragonFrontsStall()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            // Editor.logから取得した、T orientation=1 at (22,16) の直前までの実局面です。
            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 0, 27, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 27, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.I, 0, 27, 19),
                Human(PieceType.W, 270, false, 31, 12), Place(PieceType.I, 0, 27, 14),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 4, 45, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.F, 3, 26, 10),
                Human(PieceType.Z, 0, false, 24, 6), Place(PieceType.N, 0, 45, 24),
                Human(PieceType.Z, 0, false, 21, 8), Place(PieceType.I, 0, 44, 20),
                Human(PieceType.P, 180, false, 44, 1), Place(PieceType.I, 0, 44, 15),
                Human(PieceType.X, 0, false, 44, 4), Place(PieceType.L, 0, 44, 10),
                Human(PieceType.Y, 270, false, 48, 4), Place(PieceType.U, 1, 46, 8),
                Human(PieceType.P, 180, false, 41, 1), Place(PieceType.N, 3, 43, 7),
                Human(PieceType.T, 0, false, 41, 4), Place(PieceType.N, 1, 40, 9),
                Human(PieceType.L, 0, true, 34, 14), Place(PieceType.Z, 2, 36, 8),
                Human(PieceType.N, 270, true, 38, 4), Place(PieceType.Y, 7, 22, 10),
                Human(PieceType.L, 0, false, 18, 10), Place(PieceType.F, 5, 21, 13),
                Human(PieceType.I, 0, false, 18, 15),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove retreatingMove = Place(PieceType.T, 1, 22, 16);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(retreatingMove), Is.True);

            int occupiedFrontDepth = Enumerable.Range(0, GameState.BoardWidth)
                .SelectMany(x => Enumerable.Range(0, GameState.BoardHeight)
                    .Where(y => state.TryGetCell(x, y, out BoardCell cell)
                        && cell.Player == state.CurrentPlayer)
                    .Select(y => ((GameState.BoardHeight - 1) - y) * 2))
                .Max();
            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(retreatingMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(retreatingMove));
            if (selected.PieceType != PieceType.P)
            {
                PieceOrientation selectedOrientation = catalog
                    .GetOrientations(selected.PieceType)[selected.Orientation];
                int selectedFrontDepth = selectedOrientation.Tiles
                    .Select(tile => ((GameState.BoardHeight - 1)
                        - (selected.Y + tile.Y)) * 2)
                    .Max();
                Assert.That(selectedFrontDepth, Is.GreaterThan(occupiedFrontDepth), selected.ToString());
            }
        }

        [Test]
        public void MctsAgent_PrefersSafeAdvanceOverOpenBackwardDetour()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            // Editor.logから取得した、P orientation=4 at (33,28) の直前までの実局面です。
            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.Z, 90, false, 31, 12), Place(PieceType.N, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.I, 0, 14, 24),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.I, 0, 14, 19),
                Human(PieceType.T, 0, false, 15, 4), Place(PieceType.I, 0, 14, 14),
                Human(PieceType.Z, 0, false, 12, 6), Place(PieceType.N, 6, 15, 10),
                Human(PieceType.N, 90, true, 23, 5), Place(PieceType.P, 4, 46, 28),
                Human(PieceType.T, 180, false, 20, 5), Place(PieceType.L, 0, 46, 24),
                Human(PieceType.V, 270, false, 33, 15), Place(PieceType.X, 0, 49, 23),
                Human(PieceType.W, 90, false, 36, 17), Place(PieceType.X, 0, 49, 20),
                Human(PieceType.I, 0, false, 37, 21), Place(PieceType.I, 0, 49, 16),
                Human(PieceType.X, 0, false, 37, 25), Place(PieceType.P, 1, 37, 28),
                Human(PieceType.Y, 270, true, 33, 25), Place(PieceType.P, 4, 33, 28),
                Human(PieceType.P, 180, false, 49, 1), Place(PieceType.N, 0, 49, 11),
                Human(PieceType.X, 0, false, 49, 4), Place(PieceType.Y, 3, 48, 8),
                Human(PieceType.Z, 270, false, 50, 7), Place(PieceType.L, 6, 44, 7),
                Human(PieceType.P, 270, false, 45, 1), Place(PieceType.L, 7, 41, 28),
                Human(PieceType.L, 0, false, 42, 2), Place(PieceType.Y, 7, 42, 25),
                Human(PieceType.L, 0, false, 9, 8), Place(PieceType.F, 3, 27, 12),
                Human(PieceType.I, 0, false, 9, 13), Place(PieceType.N, 1, 24, 13),
                Human(PieceType.I, 0, false, 9, 18), Place(PieceType.Z, 0, 20, 14),
                Human(PieceType.Z, 270, true, 8, 22), Place(PieceType.U, 3, 18, 16),
                Human(PieceType.X, 0, false, 7, 25),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove backwardDetour = Place(PieceType.Z, 2, 20, 18);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(backwardDetour), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(backwardDetour),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(backwardDetour));
            Assert.That(selected, Is.EqualTo(Place(PieceType.L, 6, 39, 24)));
        }

        [Test]
        public void MctsAgent_AvoidsNarrowAdvanceWhenWideFrontPreservingRouteExists()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.W, 270, true, 29, 12), Place(PieceType.I, 0, 33, 18),
                Human(PieceType.P, 180, true, 33, 1), Place(PieceType.I, 0, 33, 13),
                Human(PieceType.T, 0, false, 33, 4), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.W, 90, false, 36, 6), Place(PieceType.F, 7, 15, 25),
                Human(PieceType.V, 0, false, 26, 14), Place(PieceType.I, 0, 15, 21),
                Human(PieceType.N, 0, true, 24, 17), Place(PieceType.I, 0, 15, 16),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.N, 0, 15, 11),
                Human(PieceType.X, 0, false, 15, 4), Place(PieceType.Y, 3, 14, 8),
                Human(PieceType.N, 270, false, 11, 4), Place(PieceType.Z, 0, 17, 7),
                Human(PieceType.P, 270, true, 18, 1), Place(PieceType.N, 1, 21, 6),
                Human(PieceType.N, 270, true, 22, 1),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove narrowAdvance = Place(PieceType.U, 1, 23, 4);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(narrowAdvance), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(narrowAdvance),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(narrowAdvance));
            Assert.That(selected, Is.EqualTo(Place(PieceType.N, 7, 25, 5)));
        }

        [Test]
        public void MctsAgent_ContinuesYoungThirdDragonInsteadOfReturningToCrowdedLeader()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.W, 270, true, 29, 12), Place(PieceType.I, 0, 33, 18),
                Human(PieceType.P, 180, false, 33, 1), Place(PieceType.I, 0, 33, 13),
                Human(PieceType.T, 0, false, 33, 4), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.W, 90, false, 36, 6), Place(PieceType.F, 7, 15, 25),
                Human(PieceType.V, 0, false, 26, 14), Place(PieceType.I, 0, 15, 21),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.I, 0, 15, 16),
                Human(PieceType.X, 0, false, 15, 4), Place(PieceType.Y, 3, 15, 12),
                Human(PieceType.T, 0, false, 15, 7), Place(PieceType.Z, 0, 18, 11),
                Human(PieceType.Z, 0, false, 18, 7), Place(PieceType.Z, 0, 21, 9),
                Human(PieceType.Z, 0, false, 21, 5), Place(PieceType.F, 2, 24, 8),
                Human(PieceType.Z, 0, false, 24, 3), Place(PieceType.P, 4, 46, 28),
                Human(PieceType.I, 0, false, 37, 10), Place(PieceType.L, 1, 45, 25),
                Human(PieceType.N, 0, true, 24, 17),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedLeaderMove = Place(PieceType.Y, 3, 33, 9);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedLeaderMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedLeaderMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(crowdedLeaderMove));
            Assert.That(selected, Is.EqualTo(Place(PieceType.L, 3, 40, 25)));
        }

        [Test]
        public void MctsAgent_ContinuesOpenYoungDragonAfterTwoFollowUpPieces()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.T, 1, 27, 24),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 26, 20),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.I, 0, 26, 15),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.P, 0, 45, 28),
                Human(PieceType.W, 0, false, 24, 6), Place(PieceType.F, 3, 44, 25),
                Human(PieceType.V, 270, false, 33, 15), Place(PieceType.F, 4, 41, 24),
                Human(PieceType.L, 0, true, 36, 17),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedLeaderMove = Place(PieceType.N, 0, 26, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedLeaderMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedLeaderMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(crowdedLeaderMove));
            Assert.That(selected, Is.EqualTo(Place(PieceType.F, 3, 40, 21)));
        }

        [Test]
        public void MctsAgent_PrefersWiderSecondDragonRouteOverDeferredThirdDragonMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.T, 1, 27, 24),
                Human(PieceType.I, 0, false, 30, 13), Place(PieceType.W, 1, 25, 21),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.L, 6, 22, 19),
                Human(PieceType.Y, 90, false, 15, 4), Place(PieceType.I, 0, 22, 14),
                Human(PieceType.N, 270, true, 20, 4), Place(PieceType.P, 0, 45, 28),
                Human(PieceType.W, 270, false, 31, 17), Place(PieceType.L, 1, 44, 25),
                Human(PieceType.V, 90, false, 34, 19), Place(PieceType.X, 0, 40, 25),
                Human(PieceType.T, 90, false, 36, 22), Place(PieceType.F, 3, 39, 22),
                Human(PieceType.X, 0, false, 35, 25), Place(PieceType.P, 5, 36, 28),
                Human(PieceType.Z, 0, true, 38, 26), Place(PieceType.X, 0, 33, 28),
                GameMove.Pass(), Place(PieceType.Y, 0, 33, 25),
                GameMove.Pass(),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove deferredThirdDragonMove = Place(PieceType.T, 3, 32, 21);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(deferredThirdDragonMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(deferredThirdDragonMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(deferredThirdDragonMove));
            Assert.That(selected, Is.EqualTo(Place(PieceType.N, 2, 38, 19)));
        }

        [Test]
        public void MctsAgent_SwitchesToBroadSecondDragonInsteadOfCrowdedLeaderBend()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.T, 2, 29, 16),
                Human(PieceType.N, 0, false, 33, 15), Place(PieceType.L, 6, 26, 14),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.T, 0, false, 27, 4), Place(PieceType.L, 5, 15, 25),
                Human(PieceType.Z, 270, true, 32, 19),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedLeaderBend = Place(PieceType.L, 0, 26, 9);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedLeaderBend), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedLeaderBend),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(crowdedLeaderBend));
            Assert.That(selected, Is.EqualTo(Place(PieceType.L, 7, 20, 25)));
        }

        [Test]
        public void MctsAgent_UsesThirdDragonToReduceAdvancedOpponentRoutes()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 90, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.V, 180, false, 27, 15), Place(PieceType.X, 0, 36, 18),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.Y, 3, 36, 15),
                Human(PieceType.F, 0, false, 45, 4), Place(PieceType.L, 6, 32, 14),
                Human(PieceType.P, 180, false, 33, 1), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.T, 0, false, 33, 4), Place(PieceType.L, 5, 15, 25),
                Human(PieceType.L, 0, false, 42, 6), Place(PieceType.L, 7, 20, 25),
                Human(PieceType.L, 0, false, 24, 17), Place(PieceType.Y, 7, 21, 22),
                Human(PieceType.Y, 180, true, 24, 21), Place(PieceType.L, 6, 18, 21),
                Human(PieceType.P, 180, false, 18, 1), Place(PieceType.N, 0, 18, 16),
                Human(PieceType.X, 0, false, 18, 4), Place(PieceType.X, 0, 17, 13),
                Human(PieceType.Y, 90, true, 18, 7), Place(PieceType.X, 0, 17, 10),
                Human(PieceType.L, 0, false, 14, 8), Place(PieceType.Y, 7, 32, 10),
                Human(PieceType.N, 0, false, 43, 10), Place(PieceType.T, 0, 20, 9),
                Human(PieceType.P, 180, false, 21, 1), Place(PieceType.Y, 7, 20, 6),
                Human(PieceType.U, 180, false, 22, 3), Place(PieceType.Z, 0, 36, 9),
                Human(PieceType.N, 90, false, 37, 5), Place(PieceType.Z, 0, 24, 5),
                Human(PieceType.F, 270, true, 24, 1), Place(PieceType.P, 4, 46, 28),
                Human(PieceType.F, 0, true, 27, 1), Place(PieceType.I, 0, 46, 24),
                Human(PieceType.Y, 0, true, 43, 15), Place(PieceType.P, 0, 37, 28),
                Human(PieceType.Z, 0, true, 46, 16), Place(PieceType.T, 3, 36, 25),
                Human(PieceType.W, 0, true, 49, 18),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove ignoredDefense = Place(PieceType.F, 1, 37, 22);
            GameMove thirdDragonDefense = Place(PieceType.U, 0, 47, 21);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(ignoredDefense), Is.True);
            Assert.That(legalMoves.Contains(thirdDragonDefense), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(ignoredDefense),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(ignoredDefense));
            Assert.That(selected, Is.EqualTo(thirdDragonDefense));
        }

        [Test]
        public void MctsAgent_PrefersFartherSafePieceOverModelBiasedShallowX()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 270, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.V, 270, true, 27, 15), Place(PieceType.X, 0, 36, 18),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.Y, 3, 36, 15),
                Human(PieceType.X, 0, false, 45, 4), Place(PieceType.L, 6, 32, 14),
                Human(PieceType.P, 180, false, 33, 1), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.T, 0, false, 33, 4), Place(PieceType.L, 5, 15, 25),
                Human(PieceType.N, 0, false, 46, 7), Place(PieceType.L, 7, 20, 25),
                Human(PieceType.L, 0, false, 24, 17), Place(PieceType.Y, 7, 21, 22),
                Human(PieceType.Y, 0, true, 24, 22),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove shallowModelMove = Place(PieceType.X, 0, 18, 22);
            GameMove fartherSafeMove = Place(PieceType.F, 2, 32, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(shallowModelMove), Is.True);
            Assert.That(legalMoves.Contains(fartherSafeMove), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(shallowModelMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(shallowModelMove));
            Assert.That(selected, Is.EqualTo(fartherSafeMove));
        }

        [Test]
        public void MctsAgent_StartsThirdDragonNearAdvancedOpponentRoute()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 90, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.Z, 270, true, 27, 15), Place(PieceType.Z, 0, 36, 17),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.L, 2, 39, 15),
                Human(PieceType.F, 0, false, 45, 4), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.N, 270, false, 41, 5), Place(PieceType.I, 0, 14, 24),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.I, 0, 14, 19),
                Human(PieceType.X, 0, false, 15, 4), Place(PieceType.I, 0, 14, 14),
                Human(PieceType.N, 0, true, 25, 18), Place(PieceType.V, 0, 15, 10),
                Human(PieceType.P, 180, false, 18, 1), Place(PieceType.L, 7, 19, 9),
                Human(PieceType.L, 270, false, 19, 4), Place(PieceType.X, 0, 20, 6),
                Human(PieceType.L, 0, true, 23, 5), Place(PieceType.L, 1, 38, 11),
                Human(PieceType.I, 270, false, 37, 6),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove distantModelMove = Place(PieceType.P, 4, 46, 28);
            GameMove defensiveThirdDragon = Place(PieceType.P, 1, 22, 28);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(distantModelMove), Is.True);
            Assert.That(legalMoves.Contains(defensiveThirdDragon), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(distantModelMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(distantModelMove));
            Assert.That(selected, Is.EqualTo(defensiveThirdDragon));
        }

        [Test]
        public void MctsAgent_PrefersFirstDragonAttackThatForcesOpponentHead()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 90, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.V, 180, false, 27, 15), Place(PieceType.Z, 0, 36, 17),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.L, 2, 39, 15),
                Human(PieceType.X, 0, false, 45, 4), Place(PieceType.P, 1, 22, 28),
                Human(PieceType.Z, 270, false, 46, 7), Place(PieceType.N, 0, 39, 10),
                Human(PieceType.P, 180, false, 42, 1),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove youngDragonMove = Place(PieceType.L, 2, 25, 27);
            GameMove headForcingAttack = Place(PieceType.I, 0, 38, 6);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(youngDragonMove), Is.True);
            Assert.That(legalMoves.Contains(headForcingAttack), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(youngDragonMove),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(youngDragonMove));
            Assert.That(selected, Is.EqualTo(headForcingAttack));
        }

        [Test]
        public void MctsAgent_UsesSecondDragonToStopEveryAdvanceOfOpponentLeader()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 90, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.V, 270, true, 27, 15), Place(PieceType.Z, 0, 36, 17),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.L, 2, 39, 15),
                Human(PieceType.X, 0, false, 45, 4), Place(PieceType.P, 1, 22, 28),
                Human(PieceType.N, 270, false, 41, 4), Place(PieceType.Y, 3, 39, 11),
                Human(PieceType.Y, 270, true, 37, 5), Place(PieceType.N, 1, 43, 11),
                Human(PieceType.P, 180, false, 48, 1), Place(PieceType.L, 2, 25, 27),
                Human(PieceType.T, 0, false, 48, 4), Place(PieceType.F, 7, 26, 23),
                Human(PieceType.V, 0, false, 24, 17),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove weakBlock = Place(PieceType.Z, 3, 27, 20);
            GameMove completeBlock = Place(PieceType.L, 1, 25, 20);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(weakBlock), Is.True);
            Assert.That(legalMoves.Contains(completeBlock), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(weakBlock),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261109));

            Assert.That(selected, Is.Not.EqualTo(weakBlock));
            Assert.That(selected, Is.EqualTo(completeBlock));
        }

        [Test]
        public void MctsAgent_PrefersStraightMaximumAdvanceOverShallowerWideBend()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 270, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.V, 270, true, 27, 15), Place(PieceType.Z, 0, 36, 17),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.L, 2, 39, 15),
                Human(PieceType.X, 0, false, 45, 4), Place(PieceType.P, 1, 22, 28),
                Human(PieceType.N, 0, false, 46, 7), Place(PieceType.F, 3, 38, 11),
                Human(PieceType.P, 180, true, 33, 1),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove shallowerWideBend = Place(PieceType.W, 1, 37, 8);
            GameMove straightMaximumAdvance = Place(PieceType.I, 0, 38, 7);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(shallowerWideBend), Is.True);
            Assert.That(legalMoves.Contains(straightMaximumAdvance), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(shallowerWideBend),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261110));

            Assert.That(selected, Is.Not.EqualTo(shallowerWideBend));
            Assert.That(selected, Is.EqualTo(straightMaximumAdvance));
        }

        [Test]
        public void MctsAgent_RestoresSafeOpenAdvanceHiddenByModelBiasedDeadEnd()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.T, 2, 30, 25),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.L, 2, 33, 23),
                Human(PieceType.Z, 270, true, 29, 12), Place(PieceType.T, 2, 33, 19),
                Human(PieceType.P, 180, false, 33, 1), Place(PieceType.L, 2, 36, 17),
                Human(PieceType.T, 0, false, 33, 4), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.P, 180, false, 15, 1), Place(PieceType.Y, 7, 36, 13),
                Human(PieceType.P, 180, false, 45, 1), Place(PieceType.I, 0, 14, 24),
                Human(PieceType.X, 0, false, 45, 4), Place(PieceType.I, 0, 14, 19),
                Human(PieceType.X, 0, false, 15, 4), Place(PieceType.I, 0, 14, 14),
                Human(PieceType.N, 0, false, 46, 7), Place(PieceType.W, 0, 15, 10),
                Human(PieceType.N, 180, true, 28, 16), Place(PieceType.L, 7, 19, 9),
                Human(PieceType.I, 270, false, 19, 4), Place(PieceType.L, 2, 40, 12),
                Human(PieceType.N, 270, false, 36, 4),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove modelBiasedDeadEnd = Place(PieceType.L, 1, 39, 8);
            GameMove safeOpenAdvance = Place(PieceType.L, 1, 19, 6);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(modelBiasedDeadEnd), Is.True);
            Assert.That(legalMoves.Contains(safeOpenAdvance), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(modelBiasedDeadEnd),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261110));

            Assert.That(selected, Is.Not.EqualTo(modelBiasedDeadEnd));
            Assert.That(selected, Is.EqualTo(safeOpenAdvance));
        }

        [Test]
        public void MctsAgent_AvoidsStraightAdvanceWithOnlyTwoCrowdedContinuations()
        {
            var state = new GameState();
            var rules = new GameRules();
            PieceShapeCatalog catalog = rules.ShapeCatalog;
            GameMove Human(PieceType type, int rotation, bool flipped, int x, int y)
            {
                return Place(type, catalog.GetOrientationIndex(type, rotation, flipped), x, y);
            }

            GameMove[] fixture =
            {
                Human(PieceType.P, 180, false, 30, 1), Place(PieceType.P, 4, 30, 28),
                Human(PieceType.X, 0, false, 30, 4), Place(PieceType.I, 0, 30, 24),
                Human(PieceType.I, 0, false, 30, 8), Place(PieceType.N, 0, 30, 19),
                Human(PieceType.Z, 270, false, 31, 12), Place(PieceType.I, 0, 29, 15),
                Human(PieceType.P, 180, false, 27, 1), Place(PieceType.P, 0, 14, 28),
                Human(PieceType.T, 0, false, 27, 4),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            GameMove crowdedStraightAdvance = Place(PieceType.I, 0, 29, 10);
            GameMove openBentAdvance = Place(PieceType.L, 4, 29, 10);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            Assert.That(legalMoves.Contains(crowdedStraightAdvance), Is.True);
            Assert.That(legalMoves.Contains(openBentAdvance), Is.True);

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 24,
                evaluator: new TargetMoveEvaluator(crowdedStraightAdvance),
                allowVoluntaryPass: false,
                useArrivalEvaluation: true,
                useArrivalInterference: true);
            GameMove selected = agent.SelectMove(
                state,
                legalMoves,
                rules,
                new DeterministicRandom(20261110));

            Assert.That(selected, Is.Not.EqualTo(crowdedStraightAdvance));
            Assert.That(selected, Is.EqualTo(openBentAdvance));
        }

        [Test]
        public void MctsAgent_BlocksOpponentMoveThatCreatesTwoGoalThreats()
        {
            var state = new GameState();
            var rules = new GameRules();
            GameMove[] fixture =
            {
                Place(PieceType.P, 2, 1, 1), Place(PieceType.P, 0, 2, 28),
                Place(PieceType.I, 0, 1, 5), Place(PieceType.I, 0, 2, 24),
                Place(PieceType.td, 0, 1, 9), Place(PieceType.td, 2, 2, 20),
                Place(PieceType.P, 3, 58, 1), Place(PieceType.P, 1, 55, 28),
                Place(PieceType.T, 2, 55, 2), Place(PieceType.U, 1, 57, 27),
                Place(PieceType.L, 6, 55, 6), Place(PieceType.P, 3, 1, 29),
                Place(PieceType.F, 6, 58, 8), Place(PieceType.td, 7, 55, 26),
                Place(PieceType.I, 0, 58, 12), Place(PieceType.P, 1, 54, 28),
                Place(PieceType.td, 4, 58, 16), Place(PieceType.P, 0, 6, 28),
                Place(PieceType.P, 2, 6, 1), Place(PieceType.N, 0, 6, 24),
                Place(PieceType.I, 0, 6, 5), Place(PieceType.td, 6, 5, 21),
                Place(PieceType.P, 3, 1, 1), GameMove.Pass(),
                Place(PieceType.Y, 5, 6, 9), GameMove.Pass(),
                Place(PieceType.F, 6, 9, 10), GameMove.Pass(),
                Place(PieceType.N, 4, 8, 13), GameMove.Pass(),
                Place(PieceType.I, 0, 8, 18), GameMove.Pass(),
                Place(PieceType.td, 4, 8, 22), GameMove.Pass(),
                Place(PieceType.P, 1, 5, 0), GameMove.Pass(),
                Place(PieceType.F, 6, 8, 1), GameMove.Pass(),
                Place(PieceType.Y, 2, 8, 4), GameMove.Pass(),
                Place(PieceType.T, 2, 11, 5), GameMove.Pass(),
                Place(PieceType.F, 3, 11, 8), GameMove.Pass(),
                Place(PieceType.F, 0, 12, 11), GameMove.Pass(),
                Place(PieceType.T, 2, 15, 12), GameMove.Pass(),
                Place(PieceType.N, 4, 14, 15), GameMove.Pass(),
                Place(PieceType.Y, 1, 14, 19), GameMove.Pass(),
                Place(PieceType.T, 2, 11, 20), GameMove.Pass(),
                Place(PieceType.I, 0, 11, 24),
            };
            foreach (GameMove move in fixture)
            {
                Assert.That(
                    rules.TryApplyMove(state, move, out GameResult result),
                    Is.True,
                    $"{move}: {result.RejectionReason}");
            }

            Assert.That(state.CurrentPlayer, Is.True);
            var forkMoves = new[]
            {
                Place(PieceType.T, 0, 11, 28),
                Place(PieceType.X, 0, 11, 28),
                Place(PieceType.Y, 1, 11, 28),
                Place(PieceType.Y, 5, 11, 28),
            };
            foreach (GameMove forkMove in forkMoves)
            {
                Assert.That(
                    rules.TryApplyMoveForPlayer(
                        state,
                        false,
                        forkMove,
                        out GameState afterFork,
                        out GameResult result),
                    Is.True,
                    $"{forkMove}: {result.RejectionReason}");
                Assert.That(CountWinningTouchdownTargets(afterFork, false, rules), Is.GreaterThanOrEqualTo(2));
            }

            var agent = new MctsAgent(
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 1,
                evaluator: new UniformEvaluator());
            GameMove selected = agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));
            GameState defended = rules.Clone(state);
            Assert.That(rules.TryApplyMove(defended, selected, out _), Is.True);

            int selectedForkCount = 0;
            foreach (GameMove forkMove in forkMoves)
            {
                GameState reply = rules.Clone(defended);
                if (rules.TryApplyMove(reply, forkMove, out GameResult result)
                    && !result.Winner.HasValue
                    && CountWinningTouchdownTargets(reply, false, rules) >= 2)
                {
                    selectedForkCount++;
                }
            }

            int minimumForkCount = int.MaxValue;
            foreach (GameMove defense in rules.GetLegalMoves(state))
            {
                GameState afterDefense = rules.Clone(state);
                if (!rules.TryApplyMove(afterDefense, defense, out GameResult defenseResult)
                    || defenseResult.Winner.HasValue)
                {
                    continue;
                }
                int forkCount = 0;
                foreach (GameMove forkMove in forkMoves)
                {
                    GameState reply = rules.Clone(afterDefense);
                    if (rules.TryApplyMove(reply, forkMove, out GameResult forkResult)
                        && !forkResult.Winner.HasValue
                        && CountWinningTouchdownTargets(reply, false, rules) >= 2)
                    {
                        forkCount++;
                    }
                }
                minimumForkCount = Math.Min(minimumForkCount, forkCount);
            }
            Assert.That(
                selectedForkCount,
                Is.EqualTo(minimumForkCount),
                $"選択手 {selected} は、利用可能な最善の二股防御ではありません。");
        }

        [Test]
        public void MctsAgent_BalancedCandidatesIncludeDifferentOrientations()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(
                iterationCount: 4,
                rolloutDepth: 0,
                candidateLimit: 4,
                evaluator: new FirstMoveBiasedEvaluator());

            agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));

            GameMove[] searched = agent.LastSearchStatistics.Moves
                .Where(item => item.Visits > 0)
                .Select(item => item.Move)
                .ToArray();
            Assert.That(searched, Has.Length.EqualTo(4));
            Assert.That(searched.Select(move => move.Orientation).Distinct().Count(), Is.GreaterThan(1));
        }

        [Test]
        public void MctsAgent_OpeningCandidatesAreCenteredAndHorizontallyPaired()
        {
            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(
                iterationCount: 8,
                rolloutDepth: 0,
                candidateLimit: 8,
                evaluator: new FirstMoveBiasedEvaluator(),
                allowVoluntaryPass: false);

            agent.SelectMove(
                state,
                rules.GetLegalMoves(state),
                rules,
                new DeterministicRandom(42));

            GameMove[] searched = agent.LastSearchStatistics.Moves
                .Where(item => item.Visits > 0)
                .Select(item => item.Move)
                .ToArray();
            Assert.That(searched, Has.Length.EqualTo(8));
            foreach (GameMove move in searched)
            {
                GameMove mirrored = PolicyValueFeatureEncoder.MirrorMoveHorizontally(
                    move,
                    rules.ShapeCatalog);
                Assert.That(searched, Does.Contain(mirrored));
            }

            double nearestCenterDistance = searched.Min(move =>
            {
                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(move.PieceType)[move.Orientation];
                int minimumX = orientation.Tiles.Min(tile => move.X + tile.X);
                int maximumX = orientation.Tiles.Max(tile => move.X + tile.X);
                return Math.Abs((minimumX + maximumX) - (GameState.BoardWidth - 1));
            });
            Assert.That(nearestCenterDistance, Is.LessThanOrEqualTo(1d));
        }

        [Test]
        public void MctsAgent_SameSeedProducesSameMoveAndVisitDistribution()
        {
            var state = new GameState();
            var rules = new GameRules();
            var first = new MctsAgent(iterationCount: 18, rolloutDepth: 2, candidateLimit: 6);
            var second = new MctsAgent(iterationCount: 18, rolloutDepth: 2, candidateLimit: 6);
            var legalMoves = rules.GetLegalMoves(state);

            GameMove firstMove = first.SelectMove(state, legalMoves, rules, new DeterministicRandom(123));
            GameMove secondMove = second.SelectMove(state, legalMoves, rules, new DeterministicRandom(123));

            Assert.That(secondMove, Is.EqualTo(firstMove));
            Assert.That(
                second.LastSearchStatistics.Moves.Select(move => move.Visits),
                Is.EqualTo(first.LastSearchStatistics.Moves.Select(move => move.Visits)));
            Assert.That(
                second.LastSearchStatistics.Moves.Select(move => move.MeanValue),
                Is.EqualTo(first.LastSearchStatistics.Moves.Select(move => move.MeanValue)));
        }

        [Test]
        public void MctsAgent_RootVisitSamplingDiversifiesTrainingMovesAcrossSeeds()
        {
            var state = new GameState();
            var rules = new GameRules();
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            var selectedMoves = new HashSet<GameMove>();

            for (int seed = 24400; seed < 24416; seed++)
            {
                var agent = new MctsAgent(
                    iterationCount: 16,
                    rolloutDepth: 0,
                    candidateLimit: 8,
                    evaluator: new RankedEvaluator(),
                    allowVoluntaryPass: false,
                    rootVisitSamplingMoveCount: 20);
                selectedMoves.Add(agent.SelectMove(
                    state,
                    legalMoves,
                    rules,
                    new DeterministicRandom(seed)));
            }

            Assert.That(selectedMoves.Count, Is.GreaterThan(1));
        }

        [Test]
        public void MctsAgent_MoreIterationsImprovesResultsAgainstGreedy()
        {
            const int gameCount = 20;
            var runner = new SelfPlayRunner(moveLimit: 256);
            var lowSearch = new MctsAgent(8, rolloutDepth: 3, candidateLimit: 8);
            var highSearch = new MctsAgent(32, rolloutDepth: 3, candidateLimit: 8);

            var watch = Stopwatch.StartNew();
            SelfPlaySeriesResult lowResult = runner.RunSeries(
                lowSearch,
                new GreedyAgent(),
                gameCount,
                firstSeed: 5100,
                alternateSeats: true);
            long lowElapsedMilliseconds = watch.ElapsedMilliseconds;

            watch.Restart();
            SelfPlaySeriesResult highResult = runner.RunSeries(
                highSearch,
                new GreedyAgent(),
                gameCount,
                firstSeed: 5100,
                alternateSeats: true);
            watch.Stop();

            int lowWins = lowResult.GetAgentWins(lowSearch.Id);
            int highWins = highResult.GetAgentWins(highSearch.Id);
            TestContext.WriteLine(
                $"MCTS 8回: {lowWins}/{gameCount}勝, {lowElapsedMilliseconds}ms, "
                + $"1探索平均={(double)lowSearch.TotalElapsedMilliseconds / lowSearch.TotalSearchCount:F2}ms");
            TestContext.WriteLine(
                $"MCTS 32回: {highWins}/{gameCount}勝, {watch.ElapsedMilliseconds}ms, "
                + $"1探索平均={(double)highSearch.TotalElapsedMilliseconds / highSearch.TotalSearchCount:F2}ms");

            Assert.That(lowResult.FailureCount, Is.Zero);
            Assert.That(highResult.FailureCount, Is.Zero);
            // 低探索側が全勝した場合は、それ以上の勝ち数にはできません。
            // 高探索側が性能を落とさず全勝を維持できていれば合格とします。
            if (lowWins < gameCount)
            {
                Assert.That(highWins, Is.GreaterThan(lowWins));
            }
            else
            {
                Assert.That(highWins, Is.EqualTo(gameCount));
            }
            Assert.That(highWins, Is.GreaterThan(gameCount / 2));
        }

        [Test]
        public void MixedSeries_AlternatesSeatsAndSavesSummaryAndMoves()
        {
            var runner = new SelfPlayRunner();
            SelfPlaySeriesResult series = runner.RunSeries(
                new RandomAgent(),
                new GreedyAgent(),
                4,
                3000,
                true);

            Assert.That(series.FailureCount, Is.Zero);
            Assert.That(series.Matches[0].Player1AgentId, Is.EqualTo("random-v1"));
            Assert.That(series.Matches[1].Player1AgentId, Is.EqualTo("greedy-v1"));

            string jsonl = Write(series);
            string[] lines = jsonl.Split(new[] { '\n' }, System.StringSplitOptions.RemoveEmptyEntries);
            Assert.That(lines.Length, Is.EqualTo(5));
            Assert.That(lines[0], Does.Contain("\"recordType\":\"series\""));
            Assert.That(lines[0], Does.Contain("\"winRate\":"));
            Assert.That(lines[1], Does.Contain("\"recordType\":\"match\""));
            Assert.That(lines[1], Does.Contain("\"moves\":["));
            Assert.That(lines[1], Does.Contain("\"terminationReason\":"));
        }

        [Test]
        public void IllegalAgentMove_IsRecordedAsFailureWithoutChangingRules()
        {
            var runner = new SelfPlayRunner();
            SelfPlayMatchRecord record = runner.RunMatch(new IllegalAgent(), new RandomAgent(), 1);

            Assert.That(record.IsValid, Is.False);
            Assert.That(record.Status, Is.EqualTo(GameStatus.InProgress));
            Assert.That(record.TerminationReason, Is.EqualTo(SelfPlayTerminationReason.AgentReturnedIllegalMove));
            Assert.That(record.FailureMessage, Is.Not.Empty);
        }

        [Test]
        public void MctsMatch_CapturesRootVisitDistribution()
        {
            var runner = new SelfPlayRunner(moveLimit: 1);
            SelfPlayMatchRecord record = runner.RunMatch(
                new MctsAgent(iterationCount: 6, rolloutDepth: 1, candidateLimit: 4),
                new RandomAgent(),
                7000);

            Assert.That(record.Moves, Has.Count.EqualTo(1));
            Assert.That(record.Moves[0].Search, Is.Not.Null);
            Assert.That(record.Moves[0].Search.CompletedIterations, Is.EqualTo(6));
            Assert.That(record.Moves[0].Search.TotalVisits, Is.EqualTo(6));
            Assert.That(record.Moves[0].Search.Policy.Any(item => item.Move.Equals(record.Moves[0].Move)), Is.True);
        }

        [Test]
        public void JsonlRoundTrip_RestoresMatchSearchOutcomeAndArbitraryPosition()
        {
            var runner = new SelfPlayRunner();
            SelfPlaySeriesResult original = runner.RunSeries(
                new SearchReportingPassAgent("search-a"),
                new SearchReportingPassAgent("search-b"),
                2,
                7100);

            string jsonl = Write(original);
            SelfPlayDataset dataset;
            using (var reader = new StringReader(jsonl))
            {
                dataset = SelfPlayJsonlReader.Read(reader);
            }

            Assert.That(dataset.Series.GameCount, Is.EqualTo(2));
            Assert.That(dataset.Series.Matches[0].Moves, Has.Count.EqualTo(4));
            Assert.That(dataset.Series.Matches[0].Moves.All(move => move.Search != null), Is.True);
            Assert.That(dataset.Series.Matches[0].Moves.All(move => move.Outcome.HasValue), Is.True);
            Assert.That(dataset.Series.Matches[0].Moves[0].Outcome, Is.EqualTo(-1));
            Assert.That(dataset.Series.Matches[0].Moves[1].Outcome, Is.EqualTo(1));
            Assert.That(dataset.Series.TotalMoveCount, Is.EqualTo(8));
            Assert.That(dataset.Series.TotalPassCount, Is.EqualTo(8));
            Assert.That(dataset.Series.PassMoveRate, Is.EqualTo(1d));

            GameState state = dataset.RecreateState(0, 2);
            Assert.That(state.MoveCount, Is.EqualTo(2));
            Assert.That(state.ConsecutivePasses, Is.EqualTo(2));
            Assert.That(state.CurrentPlayer, Is.False);

            SelfPlayInspectionReport report = SelfPlayDataInspector.Inspect(dataset);
            Assert.That(report.IsValid, Is.True, string.Join("\n", report.Errors));
            Assert.That(report.MatchCount, Is.EqualTo(2));
            Assert.That(report.PositionCount, Is.EqualTo(8));
            Assert.That(report.SearchRecordCount, Is.EqualTo(8));
        }

        [Test]
        public void ParallelSeries_PreservesSeedOrderAndDeterministicRecords()
        {
            const int gameCount = 6;
            var runner = new SelfPlayRunner();
            SelfPlaySeriesResult sequential = runner.RunSeries(
                new RandomAgent("random-a"),
                new RandomAgent("random-b"),
                gameCount,
                7200);
            SelfPlaySeriesResult parallel = runner.RunSeriesParallel(
                () => new RandomAgent("random-a"),
                () => new RandomAgent("random-b"),
                gameCount,
                7200,
                maxDegreeOfParallelism: 2);

            Assert.That(parallel.FailureCount, Is.Zero);
            Assert.That(parallel.Matches.Select(match => match.Seed),
                Is.EqualTo(Enumerable.Range(7200, gameCount)));
            Assert.That(Write(parallel), Is.EqualTo(Write(sequential)));
        }

        [Test]
        public void TrainingExporter_WritesVersionedSamplesAndSkipsPassMoves()
        {
            var runner = new SelfPlayRunner();
            SelfPlayMatchRecord placementMatch = runner.RunMatch(
                new SearchReportingPlacementAgent("search-a"),
                new SearchReportingPlacementAgent("search-b"),
                7300);
            SelfPlayMatchRecord passMatch = runner.RunMatch(
                new SearchReportingPassAgent("pass-a"),
                new SearchReportingPassAgent("pass-b"),
                7301);
            var series = new SelfPlaySeriesResult(new[] { placementMatch, passMatch });
            int placementCount = series.Matches.Sum(
                match => match.Moves.Count(move => !move.Move.IsPass));
            int passCount = series.Matches.Sum(
                match => match.Moves.Count(move => move.Move.IsPass));

            using (var writer = new StringWriter())
            {
                int sampleCount = PolicyValueTrainingExporter.Write(
                    writer,
                    new SelfPlayDataset(series));
                string jsonl = writer.ToString();

                Assert.That(placementCount, Is.GreaterThan(0));
                Assert.That(passCount, Is.GreaterThan(0));
                Assert.That(sampleCount, Is.EqualTo(placementCount * 2));
                Assert.That(
                    jsonl.Split(new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries),
                    Has.Length.EqualTo(1 + (placementCount * 2)));
                Assert.That(jsonl, Does.Contain("\"trainingDataVersion\":\"goryujin-training-data-v1\""));
                Assert.That(jsonl, Does.Contain("\"horizontalMirrorAugmentation\":true"));
                Assert.That(jsonl, Does.Contain($"\"stateFeatureCount\":{PolicyValueFeatureEncoder.StateFeatureCount}"));
                Assert.That(jsonl, Does.Contain("\"recordType\":\"sample\""));
                Assert.That(jsonl, Does.Contain("\"value\":"));
            }
        }

        [Test]
        public void TrainingExporter_IncludesEveryLegalMoveAndZeroVisitTargets()
        {
            var runner = new SelfPlayRunner();
            SelfPlayMatchRecord match = runner.RunMatch(
                new SearchReportingPlacementAgent("a"),
                new SearchReportingPlacementAgent("b"), 7302);
            int legalMoveCount = new GameRules().GetLegalMoves(new GameState()).Count;
            using (var writer = new StringWriter())
            {
                PolicyValueTrainingExporter.Write(writer,
                    new SelfPlayDataset(new SelfPlaySeriesResult(new[] { match })));
                string[] lines = writer.ToString().Split(
                    new[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                Assert.That(lines[0], Does.Contain("\"policyTargetMoves\":\"all-legal-v1\""));
                foreach (string sample in lines.Skip(1).Take(2))
                {
                    Assert.That(System.Text.RegularExpressions.Regex.Matches(
                        sample, "\"probability\":" ).Count, Is.EqualTo(legalMoveCount));
                    Assert.That(System.Text.RegularExpressions.Regex.Matches(
                        sample, "\"probability\":0[},]").Count, Is.EqualTo(legalMoveCount - 1));
                }
            }
        }

        [Test]
        public void HumanTrainingRecorder_WritesAllLegalMovesWithChosenMoveAsTeacher()
        {
            var state = new GameState();
            var rules = new GameRules();
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            GameMove selected = legalMoves.First(move => !move.IsPass);
            var recorder = new HumanPolicyTrainingRecorder();

            recorder.RecordChoice(state, selected, rules);

            using (var writer = new StringWriter())
            {
                int sampleCount = recorder.Write(
                    writer,
                    winner: false,
                    humanPlayer: false,
                    opponentAgentId: "cpu-test");
                string jsonl = writer.ToString();
                string[] lines = jsonl.Split(
                    new[] { '\n' },
                    StringSplitOptions.RemoveEmptyEntries);

                Assert.That(sampleCount, Is.EqualTo(2));
                Assert.That(lines, Has.Length.EqualTo(3));
                Assert.That(lines[0], Does.Contain("\"source\":\"human-vs-cpu\""));
                Assert.That(lines[0], Does.Contain("\"humanWon\":true"));
                Assert.That(
                    lines[1].Split(new[] { "\"move\":" }, StringSplitOptions.None).Length - 1,
                    Is.EqualTo(legalMoves.Count));
                Assert.That(
                    lines[2].Split(new[] { "\"move\":" }, StringSplitOptions.None).Length - 1,
                    Is.EqualTo(legalMoves.Count));
                Assert.That(
                    lines[1].Split(new[] { "\"probability\":1" }, StringSplitOptions.None).Length - 1,
                    Is.EqualTo(1));
                Assert.That(lines[1], Does.Contain("\"value\":1"));
            }
        }

        [Test]
        public void HumanTrainingRecorder_DoesNotTreatPassAsExpertMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            var recorder = new HumanPolicyTrainingRecorder();

            recorder.RecordChoice(state, GameMove.Pass(), rules);

            Assert.That(recorder.SampleCount, Is.Zero);
        }

        [Test]
        public void HumanTrainingRecorder_UsesFinalLossAsNegativePositionValue()
        {
            var state = new GameState();
            var rules = new GameRules();
            GameMove selected = rules.GetLegalMoves(state).First(move => !move.IsPass);
            var recorder = new HumanPolicyTrainingRecorder();
            recorder.RecordChoice(state, selected, rules);

            using (var writer = new StringWriter())
            {
                recorder.Write(
                    writer,
                    winner: true,
                    humanPlayer: false,
                    opponentAgentId: "cpu-hard-model-v1");
                string jsonl = writer.ToString();

                Assert.That(jsonl, Does.Contain("\"humanWon\":false"));
                Assert.That(
                    jsonl.Split(new[] { "\"value\":-1" }, StringSplitOptions.None).Length - 1,
                    Is.EqualTo(2));
            }
        }

        [Test]
        public void ModelEvaluation_UsesExactFiftyFivePercentAcceptanceBoundary()
        {
            SelfPlayMatchRecord Match(bool candidateWon, bool candidateIsPlayer1)
            {
                string player1 = candidateIsPlayer1
                    ? ModelEvaluationRunner.CandidateAgentId
                    : ModelEvaluationRunner.IncumbentAgentId;
                string player2 = candidateIsPlayer1
                    ? ModelEvaluationRunner.IncumbentAgentId
                    : ModelEvaluationRunner.CandidateAgentId;
                bool player2Won = candidateWon != candidateIsPlayer1;
                return new SelfPlayMatchRecord(
                    1,
                    player1,
                    player2,
                    Array.Empty<SelfPlayMoveRecord>(),
                    player2Won ? GameStatus.Player2Won : GameStatus.Player1Won,
                    SelfPlayTerminationReason.FourConsecutivePasses,
                    null,
                    4,
                    1,
                    1);
            }

            SelfPlayMatchRecord[] acceptedMatches = Enumerable.Range(0, 20)
                .Select(index => Match(index < 11, (index & 1) == 0))
                .ToArray();
            ModelEvaluationResult accepted = ModelEvaluationResult.FromSeries(
                new SelfPlaySeriesResult(acceptedMatches),
                0.55d);
            SelfPlayMatchRecord[] rejectedMatches = Enumerable.Range(0, 20)
                .Select(index => Match(index < 10, (index & 1) == 0))
                .ToArray();
            ModelEvaluationResult rejected = ModelEvaluationResult.FromSeries(
                new SelfPlaySeriesResult(rejectedMatches),
                0.55d);

            Assert.That(accepted.CandidateWinRate, Is.EqualTo(0.55d));
            Assert.That(accepted.IsAccepted, Is.True);
            Assert.That(rejected.CandidateWinRate, Is.EqualTo(0.50d));
            Assert.That(rejected.IsAccepted, Is.False);
            Assert.That(
                accepted.Series.Matches.Count(
                    match => match.Player1AgentId == ModelEvaluationRunner.CandidateAgentId),
                Is.EqualTo(10));
            Assert.That(
                accepted.Series.Matches.Count(
                    match => match.Player2AgentId == ModelEvaluationRunner.CandidateAgentId),
                Is.EqualTo(10));
        }

        [Test]
        public void PolicyValueModel_EmbeddedPredictionMatchesAndCanDriveMcts()
        {
            string json = BuildZeroModelJson();
            PolicyValueModel model;
            using (var reader = new StringReader(json))
            {
                model = PolicyValueModel.Read(reader);
            }

            Assert.That(model.VerifyEmbeddedPrediction(1e-12, out string message), Is.True, message);

            var state = new GameState();
            var rules = new GameRules();
            var agent = new MctsAgent(
                iterationCount: 4,
                rolloutDepth: 0,
                candidateLimit: 4,
                evaluator: model);
            IReadOnlyList<GameMove> legalMoves = rules.GetLegalMoves(state);
            GameMove selected = agent.SelectMove(state, legalMoves, rules, new DeterministicRandom(99));

            Assert.That(legalMoves.Contains(selected), Is.True);
            Assert.That(agent.Evaluator, Is.SameAs(model));
            Assert.That(agent.LastSearchStatistics.CompletedIterations, Is.EqualTo(4));
        }

        [Test]
        public void ModelEvaluation_AcceptsOnlyWhenWinRateAndAllMatchesPass()
        {
            SelfPlayMatchRecord CandidateWin(string player1, string player2, bool player2Won)
            {
                return new SelfPlayMatchRecord(
                    1,
                    player1,
                    player2,
                    Array.Empty<SelfPlayMoveRecord>(),
                    player2Won ? GameStatus.Player2Won : GameStatus.Player1Won,
                    SelfPlayTerminationReason.FourConsecutivePasses,
                    null,
                    4,
                    1,
                    1);
            }

            var passingSeries = new SelfPlaySeriesResult(new[]
            {
                CandidateWin(ModelEvaluationRunner.CandidateAgentId, ModelEvaluationRunner.IncumbentAgentId, false),
                CandidateWin(ModelEvaluationRunner.IncumbentAgentId, ModelEvaluationRunner.CandidateAgentId, true),
                CandidateWin(ModelEvaluationRunner.CandidateAgentId, ModelEvaluationRunner.IncumbentAgentId, false),
                CandidateWin(ModelEvaluationRunner.IncumbentAgentId, ModelEvaluationRunner.CandidateAgentId, false),
            });
            ModelEvaluationResult passing = ModelEvaluationResult.FromSeries(passingSeries, 0.75d);

            Assert.That(passing.CandidateWins, Is.EqualTo(3));
            Assert.That(passing.IncumbentWins, Is.EqualTo(1));
            Assert.That(passing.CandidateWinRate, Is.EqualTo(0.75d));
            Assert.That(passing.IsAccepted, Is.True);

            var failedMatch = new SelfPlayMatchRecord(
                2,
                ModelEvaluationRunner.CandidateAgentId,
                ModelEvaluationRunner.IncumbentAgentId,
                Array.Empty<SelfPlayMoveRecord>(),
                GameStatus.InProgress,
                SelfPlayTerminationReason.Exception,
                "test failure",
                0,
                0,
                0);
            ModelEvaluationResult withFailure = ModelEvaluationResult.FromSeries(
                new SelfPlaySeriesResult(new[] { passingSeries.Matches[0], failedMatch }),
                0.5d);

            Assert.That(withFailure.CandidateWinRate, Is.EqualTo(1d));
            Assert.That(withFailure.IsAccepted, Is.False);
        }

        [Test]
        public void ModelEvaluation_OpeningSamplingDiversifiesMovesAcrossSeeds()
        {
            const int gameCount = 16;
            var runner = new ModelEvaluationRunner(new SelfPlayRunner(moveLimit: 1));
            var settings = new ModelEvaluationSettings(
                gameCount,
                firstSeed: 24400,
                iterationCount: 16,
                rolloutDepth: 0,
                candidateLimit: 8,
                workerCount: 1,
                minimumWinRate: 0.5d);
            var evaluator = new RankedEvaluator();

            ModelEvaluationResult result = runner.Evaluate(evaluator, evaluator, settings);
            int distinctOpeningMoves = result.Series.Matches
                .Select(match => match.Moves[0].Move)
                .Distinct()
                .Count();

            Assert.That(ModelEvaluationRunner.OpeningSamplingMoveCount, Is.EqualTo(8));
            Assert.That(result.Series.GameCount, Is.EqualTo(gameCount));
            Assert.That(distinctOpeningMoves, Is.GreaterThan(1));
        }

        [Test]
        public void ModelEvaluationSettings_CanMatchRuntimeHardPassBehavior()
        {
            var settings = new ModelEvaluationSettings(
                gameCount: 2,
                firstSeed: 1,
                iterationCount: 1,
                rolloutDepth: 0,
                candidateLimit: 1,
                workerCount: 1,
                minimumWinRate: 0.55d,
                allowVoluntaryPass: true);

            Assert.That(settings.AllowVoluntaryPass, Is.True);
        }

        [Test]
        public void FeatureEncoder_ProducesFiniteFixedLengthInputs()
        {
            var state = new GameState();
            var rules = new GameRules();
            double[] stateFeatures = PolicyValueFeatureEncoder.EncodeState(state);
            GameMove move = rules.GetLegalMoves(state).First(item => !item.IsPass);
            double[] moveFeatures = PolicyValueFeatureEncoder.EncodeMove(state, move, rules.ShapeCatalog);

            Assert.That(stateFeatures, Has.Length.EqualTo(PolicyValueFeatureEncoder.StateFeatureCount));
            Assert.That(moveFeatures, Has.Length.EqualTo(PolicyValueFeatureEncoder.MoveFeatureCount));
            Assert.That(stateFeatures.All(value => !double.IsNaN(value) && !double.IsInfinity(value)), Is.True);
            Assert.That(moveFeatures.All(value => !double.IsNaN(value) && !double.IsInfinity(value)), Is.True);
        }

        [Test]
        public void FeatureEncoder_HorizontalMirrorReversesColumnsAndMoves()
        {
            var state = new GameState();
            var rules = new GameRules();
            IReadOnlyList<GameMove> openingMoves = rules.GetLegalMoves(state);
            GameMove openingMove = openingMoves
                .Where(move => !move.IsPass)
                .OrderBy(move => move.X)
                .First();
            GameMove mirroredMove = PolicyValueFeatureEncoder.MirrorMoveHorizontally(
                openingMove,
                rules.ShapeCatalog);

            Assert.That(openingMoves, Does.Contain(mirroredMove));
            Assert.That(
                PolicyValueFeatureEncoder.MirrorMoveHorizontally(
                    mirroredMove,
                    rules.ShapeCatalog),
                Is.EqualTo(openingMove));
            Assert.That(rules.TryApplyMove(state, openingMove, out _), Is.True);

            double[] original = PolicyValueFeatureEncoder.EncodeState(state);
            double[] mirrored = PolicyValueFeatureEncoder.EncodeHorizontallyMirroredState(state);
            const int columnOffset = 120;
            const int columnFeatureCount = 4 * GameState.BoardWidth;
            for (int index = 0; index < original.Length; index++)
            {
                if (index >= columnOffset && index < columnOffset + columnFeatureCount)
                {
                    int relativeIndex = index - columnOffset;
                    int channel = relativeIndex / GameState.BoardWidth;
                    int x = relativeIndex % GameState.BoardWidth;
                    int expectedIndex = columnOffset
                        + (channel * GameState.BoardWidth)
                        + (GameState.BoardWidth - 1 - x);
                    Assert.That(mirrored[index], Is.EqualTo(original[expectedIndex]));
                }
                else
                {
                    Assert.That(mirrored[index], Is.EqualTo(original[index]));
                }
            }
        }

        private static string Write(SelfPlaySeriesResult series)
        {
            using (var writer = new StringWriter())
            {
                SelfPlayJsonlWriter.Write(writer, series);
                return writer.ToString().Replace("\r\n", "\n");
            }
        }

        private static string BuildZeroModelJson()
        {
            var builder = new StringBuilder();
            builder.Append("{\"formatVersion\":1,\"id\":\"zero-test\"");
            builder.Append(",\"modelVersion\":\"goryujin-policy-value-v1\"");
            builder.Append(",\"rulesVersion\":\"goryujin-rules-v1\"");
            builder.Append(",\"stateVersion\":\"goryujin-state-v1\"");
            builder.Append(",\"actionVersion\":\"goryujin-action-v1\"");
            builder.Append(",\"stateFeatureCount\":").Append(PolicyValueFeatureEncoder.StateFeatureCount);
            builder.Append(",\"moveFeatureCount\":").Append(PolicyValueFeatureEncoder.MoveFeatureCount);
            builder.Append(",\"hiddenSize\":1,\"value\":");
            AppendZeroNetwork(builder, PolicyValueFeatureEncoder.StateFeatureCount);
            builder.Append(",\"policy\":");
            AppendZeroNetwork(
                builder,
                PolicyValueFeatureEncoder.StateFeatureCount + PolicyValueFeatureEncoder.MoveFeatureCount);
            builder.Append(",\"verification\":{\"state\":");
            AppendZeros(builder, PolicyValueFeatureEncoder.StateFeatureCount);
            builder.Append(",\"moves\":[");
            AppendZeros(builder, PolicyValueFeatureEncoder.MoveFeatureCount);
            builder.Append(',');
            AppendZeros(builder, PolicyValueFeatureEncoder.MoveFeatureCount);
            builder.Append("],\"value\":0,\"policy\":[0.5,0.5]}}");
            return builder.ToString();
        }

        private static void AppendZeroNetwork(StringBuilder builder, int inputSize)
        {
            builder.Append("{\"inputWeights\":");
            AppendZeros(builder, inputSize);
            builder.Append(",\"hiddenBias\":[0],\"outputWeights\":[0],\"outputBias\":0}");
        }

        private static void AppendZeros(StringBuilder builder, int count)
        {
            builder.Append('[');
            for (int i = 0; i < count; i++)
            {
                if (i > 0) builder.Append(',');
                builder.Append('0');
            }
            builder.Append(']');
        }

        private static void AssertReplayMatchesRecord(SelfPlayMatchRecord record)
        {
            var rules = new GameRules();
            var state = new GameState();
            foreach (SelfPlayMoveRecord played in record.Moves)
            {
                Assert.That(state.CurrentPlayer, Is.EqualTo(played.Player), $"ply={played.Ply}");
                Assert.That(rules.GetLegalMoves(state).Contains(played.Move), Is.True, $"ply={played.Ply}: {played.Move}");
                Assert.That(
                    rules.TryApplyMove(state, played.Move, out GameResult result),
                    Is.True,
                    $"ply={played.Ply}: {result.RejectionReason}");
            }

            Assert.That(state.Status, Is.EqualTo(record.Status));
            Assert.That(state.Player1Depth, Is.EqualTo(record.Player1Depth));
            Assert.That(state.Player2Depth, Is.EqualTo(record.Player2Depth));
        }

        private static GameMove Place(PieceType pieceType, int orientation, int x, int y)
        {
            return GameMove.Place(pieceType, orientation, x, y);
        }

        private static int CountWinningTouchdownTargets(
            GameState state,
            bool player,
            GameRules rules)
        {
            var targets = new HashSet<MagnetPoint>();
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            foreach (GameMove move in rules.GetLegalTouchdownMoves(state, player))
            {
                if (!rules.TryApplyMoveForPlayer(
                        state,
                        player,
                        move,
                        out _,
                        out GameResult result)
                    || result.Winner != player)
                {
                    continue;
                }

                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(PieceType.td)[move.Orientation];
                foreach (MagnetPoint local in orientation.Magnets)
                {
                    var world = new MagnetPoint(
                        local.X2 + (move.X * 2),
                        local.Y2 + (move.Y * 2));
                    if (magnets.Any(target => target.Player == player && target.Position.Equals(world)))
                    {
                        targets.Add(world);
                    }
                }
            }

            return targets.Count;
        }

        private static bool KeepsPlacedDragonContinuable(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            GameState next = rules.Clone(state);
            if (!rules.TryApplyMove(next, move, out GameResult result))
            {
                return false;
            }

            if (result.Status != GameStatus.InProgress)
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

        private static bool OpponentCanStopPlacedDragon(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            Assert.That(
                TryGetConnectedDragonId(
                    state,
                    move,
                    player,
                    rules.ShapeCatalog,
                    out int dragonId),
                Is.True,
                move.ToString());

            GameState next = rules.Clone(state);
            Assert.That(rules.TryApplyMove(next, move, out _), Is.True, move.ToString());
            var continuationCells = new HashSet<GridPoint>();
            foreach (GameMove continuation in rules.GetLegalMoves(next, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        next,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId)
                    || connectedDragonId != dragonId)
                {
                    continue;
                }

                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(continuation.PieceType)[continuation.Orientation];
                foreach (GridPoint tile in orientation.Tiles)
                {
                    continuationCells.Add(new GridPoint(
                        continuation.X + tile.X,
                        continuation.Y + tile.Y));
                }
            }

            foreach (GameMove response in rules.GetLegalMoves(next))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(response, continuationCells, rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(next);
                if (rules.TryApplyMove(reply, response, out _)
                    && !rules.HasNormalContinuation(reply, player, dragonId))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool OpponentCanPushPlacedDragonFrontBack(
            GameState state,
            GameMove move,
            GameRules rules)
        {
            bool player = state.CurrentPlayer;
            Assert.That(
                TryGetConnectedDragonId(
                    state,
                    move,
                    player,
                    rules.ShapeCatalog,
                    out int dragonId),
                Is.True,
                move.ToString());

            GameState next = rules.Clone(state);
            Assert.That(rules.TryApplyMove(next, move, out _), Is.True, move.ToString());
            int frontDepth = GetDragonUsableFrontDepth(next, player, dragonId, rules);
            Assert.That(frontDepth, Is.GreaterThan(int.MinValue));

            var frontContinuationCells = new HashSet<GridPoint>();
            foreach (GameMove continuation in rules.GetLegalMoves(next, player))
            {
                if (continuation.IsPass
                    || continuation.PieceType == PieceType.P
                    || continuation.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        next,
                        continuation,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId)
                    || connectedDragonId != dragonId
                    || GetConnectedFrontDepth(next, continuation, player, rules.ShapeCatalog)
                        < frontDepth)
                {
                    continue;
                }

                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(continuation.PieceType)[continuation.Orientation];
                foreach (GridPoint tile in orientation.Tiles)
                {
                    frontContinuationCells.Add(new GridPoint(
                        continuation.X + tile.X,
                        continuation.Y + tile.Y));
                }
            }

            foreach (GameMove response in rules.GetLegalMoves(next))
            {
                if (response.IsPass
                    || !MoveTouchesAnyCell(
                        response,
                        frontContinuationCells,
                        rules.ShapeCatalog))
                {
                    continue;
                }

                GameState reply = rules.Clone(next);
                if (rules.TryApplyMove(reply, response, out _)
                    && GetDragonUsableFrontDepth(reply, player, dragonId, rules) < frontDepth)
                {
                    return true;
                }
            }

            return false;
        }

        private static int GetDragonUsableFrontDepth(
            GameState state,
            bool player,
            int dragonId,
            GameRules rules)
        {
            int maximum = int.MinValue;
            foreach (GameMove move in rules.GetLegalMoves(state, player))
            {
                if (move.IsPass
                    || move.PieceType == PieceType.P
                    || move.PieceType == PieceType.td
                    || !TryGetConnectedDragonId(
                        state,
                        move,
                        player,
                        rules.ShapeCatalog,
                        out int connectedDragonId)
                    || connectedDragonId != dragonId)
                {
                    continue;
                }

                maximum = Math.Max(
                    maximum,
                    GetConnectedFrontDepth(state, move, player, rules.ShapeCatalog));
            }
            return maximum;
        }

        private static int GetConnectedFrontDepth(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                foreach (MagnetInfo magnet in state.GetMagnets())
                {
                    if (magnet.Player == player && magnet.Position.Equals(world))
                    {
                        return player
                            ? ((GameState.BoardHeight - 1) * 2) - world.Y2
                            : world.Y2;
                    }
                }
            }

            return int.MinValue;
        }

        private static bool TryGetConnectedDragonId(
            GameState state,
            GameMove move,
            bool player,
            PieceShapeCatalog catalog,
            out int dragonId)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            foreach (MagnetPoint local in orientation.Magnets)
            {
                var world = new MagnetPoint(
                    local.X2 + (move.X * 2),
                    local.Y2 + (move.Y * 2));
                foreach (MagnetInfo magnet in state.GetMagnets())
                {
                    if (magnet.Player == player && magnet.Position.Equals(world))
                    {
                        dragonId = magnet.DragonId;
                        return true;
                    }
                }
            }

            dragonId = -1;
            return false;
        }

        private static bool MoveTouchesAnyCell(
            GameMove move,
            HashSet<GridPoint> cells,
            PieceShapeCatalog catalog)
        {
            PieceOrientation orientation = catalog.GetOrientations(move.PieceType)[move.Orientation];
            return orientation.Tiles.Any(tile => cells.Contains(new GridPoint(
                move.X + tile.X,
                move.Y + tile.Y)));
        }

        private static int GetUsableFrontDepth(GameState state, bool player, GameRules rules)
        {
            int maximum = int.MinValue;
            IReadOnlyList<MagnetInfo> magnets = state.GetMagnets();
            foreach (GameMove move in rules.GetLegalMoves(state, player))
            {
                if (move.IsPass || move.PieceType == PieceType.P || move.PieceType == PieceType.td)
                {
                    continue;
                }

                PieceOrientation orientation = rules.ShapeCatalog
                    .GetOrientations(move.PieceType)[move.Orientation];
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

                        int depth = player
                            ? ((GameState.BoardHeight - 1) * 2) - world.Y2
                            : world.Y2;
                        maximum = Math.Max(maximum, depth);
                    }
                }
            }

            return maximum;
        }

        private static void ApplyPass(GameState state, GameRules rules)
        {
            Assert.That(rules.TryApplyMove(state, GameMove.Pass(), out GameResult result), Is.True);
            Assert.That(result.MoveApplied, Is.True);
        }

        private sealed class IllegalAgent : IRyujinAgent
        {
            public string Id => "illegal-test";

            public GameMove SelectMove(
                GameState state,
                System.Collections.Generic.IReadOnlyList<GameMove> legalMoves,
                GameRules rules,
                DeterministicRandom random)
            {
                return GameMove.Place(PieceType.F, 0, -100, -100);
            }
        }

        private sealed class PassBiasedEvaluator : IPolicyValueEvaluator
        {
            public string Id => "pass-biased-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(
                    0d,
                    legalMoves.Select(move => move.IsPass ? 1d : 0d).ToArray());
            }
        }

        private sealed class FirstMoveBiasedEvaluator : IPolicyValueEvaluator
        {
            public string Id => "first-move-biased-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                var policy = new double[legalMoves.Count];
                if (policy.Length > 0)
                {
                    policy[0] = 1d;
                }
                return new PolicyValuePrediction(0d, policy);
            }
        }

        private sealed class TouchdownBiasedEvaluator : IPolicyValueEvaluator
        {
            public string Id => "touchdown-biased-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(
                    0d,
                    legalMoves.Select(move => move.PieceType == PieceType.td ? 1d : 0d).ToArray());
            }
        }

        private sealed class TargetMoveEvaluator : IPolicyValueEvaluator
        {
            private readonly GameMove target;

            public TargetMoveEvaluator(GameMove target)
            {
                this.target = target;
            }

            public string Id => "target-move-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(
                    0d,
                    legalMoves.Select(move => move.Equals(target) ? 1d : 0.000001d).ToArray());
            }
        }

        private sealed class UniformEvaluator : IPolicyValueEvaluator
        {
            public string Id => "uniform-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(
                    0d,
                    Enumerable.Repeat(1d, legalMoves.Count).ToArray());
            }
        }

        private sealed class RankedEvaluator : IPolicyValueEvaluator
        {
            public string Id => "ranked-test";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(
                    0d,
                    legalMoves.Select((move, index) => (double)(legalMoves.Count - index)).ToArray());
            }
        }

        private sealed class SearchReportingPlacementAgent : IRyujinAgent, ISearchStatisticsProvider
        {
            public string Id { get; }
            public MctsSearchStatistics LastSearchStatistics { get; private set; }

            public SearchReportingPlacementAgent(string id)
            {
                Id = id;
            }

            public GameMove SelectMove(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                GameRules rules,
                DeterministicRandom random)
            {
                GameMove selected = legalMoves.FirstOrDefault(move => !move.IsPass)
                    ?? legalMoves.Single(move => move.IsPass);
                LastSearchStatistics = new MctsSearchStatistics(
                    1,
                    0,
                    legalMoves.Select(move => new MctsMoveStatistics(
                        move,
                        move.Equals(selected) ? 1 : 0,
                        0d)));
                return selected;
            }
        }

        private sealed class SearchReportingPassAgent : IRyujinAgent, ISearchStatisticsProvider
        {
            public string Id { get; }
            public MctsSearchStatistics LastSearchStatistics { get; private set; }

            public SearchReportingPassAgent(string id)
            {
                Id = id;
            }

            public GameMove SelectMove(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                GameRules rules,
                DeterministicRandom random)
            {
                GameMove selected = legalMoves.Single(move => move.IsPass);
                LastSearchStatistics = new MctsSearchStatistics(
                    1,
                    0,
                    legalMoves.Select(move => new MctsMoveStatistics(
                        move,
                        move.Equals(selected) ? 1 : 0,
                        0d)));
                return selected;
            }
        }
    }
}
