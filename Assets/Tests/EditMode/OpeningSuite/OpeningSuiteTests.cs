using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.OpeningSuite.Tests
{
    [TestFixture]
    public sealed class OpeningSuiteTests
    {
        private static OpeningSuiteGenerationResult generated;

        [OneTimeSetUp]
        public void GenerateOnce()
        {
            generated = OpeningSuiteGenerator.Generate();
        }

        [Test]
        public void GeneratorProducesRequiredDistributionAndBalancedResumeTurns()
        {
            OpeningSuiteManifest manifest = generated.Manifest;
            Assert.That(manifest.openings, Has.Length.EqualTo(24));
            for (int ply = 8; ply <= 13; ply++)
            {
                Assert.That(manifest.openings.Count(item => item.plyCount == ply), Is.EqualTo(4));
            }
            Assert.That(manifest.openings.Count(item => !item.expectedCurrentPlayer), Is.EqualTo(12));
            Assert.That(manifest.openings.Count(item => item.expectedCurrentPlayer), Is.EqualTo(12));
        }

        [Test]
        public void EveryOpeningReplaysLegallyAndPassesQualityChecks()
        {
            var rules = new GameRules();
            OpeningSuiteStateReplayer.ValidateManifest(generated.Manifest, rules);
            foreach (OpeningSuiteEntry opening in generated.Manifest.openings)
            {
                GameState first = OpeningSuiteStateReplayer.Replay(opening, rules);
                GameState second = OpeningSuiteStateReplayer.Replay(opening, rules);
                Assert.That(first.IsFinished, Is.False, opening.openingId);
                Assert.That(first.CurrentPlayer, Is.EqualTo(opening.expectedCurrentPlayer), opening.openingId);
                Assert.That(OpeningSuiteStateReplayer.ComputeStateSha256(first),
                    Is.EqualTo(OpeningSuiteStateReplayer.ComputeStateSha256(second)), opening.openingId);
                Assert.That(OpeningSuiteStateReplayer.ComputeLegalMoveSha256(first, rules),
                    Is.EqualTo(OpeningSuiteStateReplayer.ComputeLegalMoveSha256(second, rules)), opening.openingId);
                Assert.That(OpeningSuiteStateReplayer.HasImmediateWin(first, false, rules), Is.False, opening.openingId);
                Assert.That(OpeningSuiteStateReplayer.HasImmediateWin(first, true, rules), Is.False, opening.openingId);
            }
        }

        [Test]
        public void ExactAndHorizontalMirrorCanonicalHashesAreUnique()
        {
            Assert.That(generated.Manifest.openings.Select(item => item.stateSha256).Distinct().Count(), Is.EqualTo(24));
            Assert.That(generated.Manifest.openings.Select(item => item.canonicalMirrorSha256).Distinct().Count(), Is.EqualTo(24));
        }

        [Test]
        public void SameConditionsRegenerateByteIdenticalSuite()
        {
            string first = OpeningSuiteStorage.Serialize(generated.Manifest);
            string second = OpeningSuiteStorage.Serialize(OpeningSuiteGenerator.Generate().Manifest);
            Assert.That(second, Is.EqualTo(first));
            Assert.That(OpeningSuiteStorage.ComputeTextSha256(second),
                Is.EqualTo(OpeningSuiteStorage.ComputeTextSha256(first)));
        }

        [Test]
        public void MatchRunnerKeepsOpeningAndOnlySwapsAgentSeats()
        {
            OpeningSuiteEntry opening = generated.Manifest.openings[0];
            var runner = new OpeningSuiteMatchRunner();
            var agentA = new PassAgent("agent-a");
            var agentB = new PassAgent("agent-b");
            SelfPlayMatchRecord first = runner.RunMatch(opening, agentA, agentB, opening.matchSeed);
            SelfPlayMatchRecord second = runner.RunMatch(opening, agentB, agentA, opening.matchSeed);

            Assert.That(first.Player1AgentId, Is.EqualTo("agent-a"));
            Assert.That(second.Player1AgentId, Is.EqualTo("agent-b"));
            Assert.That(first.Moves.Count, Is.EqualTo(second.Moves.Count));
            for (int i = 0; i < opening.plyCount; i++)
            {
                Assert.That(first.Moves[i].Move, Is.EqualTo(second.Moves[i].Move));
                Assert.That(first.Moves[i].Player, Is.EqualTo(second.Moves[i].Player));
            }
        }

        [Test]
        public void StatisticsUseOpeningPairsRatherThanIndependentGames()
        {
            OpeningSuiteEntry firstOpening = generated.Manifest.openings[0];
            OpeningSuiteEntry secondOpening = generated.Manifest.openings[1];
            var games = new[]
            {
                Game(firstOpening, true, GameStatus.Player1Won),
                Game(firstOpening, false, GameStatus.Player2Won),
                Game(secondOpening, true, GameStatus.Player2Won),
                Game(secondOpening, false, GameStatus.Player2Won),
            };
            OpeningEvaluationSummary summary = OpeningSuiteStatistics.Build(games, "new", 1234, 1000);
            Assert.That(summary.openingCount, Is.EqualTo(2));
            Assert.That(summary.gameCount, Is.EqualTo(4));
            Assert.That(summary.newWins, Is.EqualTo(3));
            Assert.That(summary.newLosses, Is.EqualTo(1));
            Assert.That(summary.newSweepPairs, Is.EqualTo(1));
            Assert.That(summary.splitPairs, Is.EqualTo(1));
            Assert.That(summary.pairMeanScore, Is.EqualTo(0.75d));
        }

        [Test]
        public void NormalAgentFactoryMatchesProductionSearchSettings()
        {
            MctsAgent agent = NormalModelOpeningSuiteEvaluation.CreateNormalAgent(
                new UniformEvaluator(),
                "test-agent");
            Assert.That(agent.IterationCount, Is.EqualTo(64));
            Assert.That(agent.RolloutDepth, Is.EqualTo(0));
            Assert.That(agent.CandidateLimit, Is.EqualTo(12));
            Assert.That(agent.RootVisitSamplingMoveCount, Is.EqualTo(0));
            Assert.That(agent.UseArrivalEvaluation, Is.True);
            Assert.That(agent.UseArrivalInterference, Is.True);
        }

        [Test]
        public void FixedHashRejectsModifiedOrDifferentSuiteFile()
        {
            string directory = Path.Combine(Path.GetTempPath(), "goryujin-opening-suite-tests");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(path, OpeningSuiteStorage.Serialize(generated.Manifest) + " ");
                Assert.Throws<InvalidDataException>(() => OpeningSuiteStorage.Load(path, true));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }

        private static OpeningEvaluationGame Game(
            OpeningSuiteEntry opening,
            bool newIsPlayer1,
            GameStatus status)
        {
            var match = new SelfPlayMatchRecord(
                opening.matchSeed,
                newIsPlayer1 ? "new" : "old",
                newIsPlayer1 ? "old" : "new",
                Array.Empty<SelfPlayMoveRecord>(),
                status,
                SelfPlayTerminationReason.Touchdown,
                null,
                0,
                0,
                0);
            return new OpeningEvaluationGame(opening, newIsPlayer1, match, 0d);
        }

        private sealed class PassAgent : IRyujinAgent
        {
            public string Id { get; }

            public PassAgent(string id)
            {
                Id = id;
            }

            public GameMove SelectMove(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                GameRules rules,
                DeterministicRandom random)
            {
                return legalMoves.First(move => move.IsPass);
            }
        }

        private sealed class UniformEvaluator : IPolicyValueEvaluator
        {
            public string Id => "uniform";

            public PolicyValuePrediction Predict(
                GameState state,
                IReadOnlyList<GameMove> legalMoves,
                PieceShapeCatalog catalog)
            {
                return new PolicyValuePrediction(0d, Enumerable.Repeat(1d, legalMoves.Count).ToArray());
            }
        }
    }
}
