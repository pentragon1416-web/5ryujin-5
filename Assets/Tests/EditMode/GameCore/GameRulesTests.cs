using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;

namespace Goryujin.GameCore.Tests
{
    public sealed class GameRulesTests
    {
        private GameRules rules;
        private PieceShapeCatalog catalog;

        [SetUp]
        public void SetUp()
        {
            catalog = new PieceShapeCatalog();
            rules = new GameRules(catalog);
        }

        [Test]
        public void InitialState_HasExpectedBoardTurnAndStocks()
        {
            var state = new GameState();

            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.Zero);
            Assert.That(state.Player1Depth, Is.Zero);
            Assert.That(state.Player2Depth, Is.Zero);
            Assert.That(state.GetRemainingPieces(false, PieceType.F), Is.EqualTo(5));
            Assert.That(state.GetRemainingPieces(true, PieceType.Z), Is.EqualTo(5));
            Assert.That(state.GetRemainingPieces(false, PieceType.td), Is.Zero);
        }

        [Test]
        public void ShapeCatalog_GeneratesFiveDistinctTilesForEveryOrientation()
        {
            foreach (PieceType type in System.Enum.GetValues(typeof(PieceType)))
            {
                IReadOnlyList<PieceOrientation> orientations = catalog.GetOrientations(type);
                Assert.That(orientations, Is.Not.Empty, type.ToString());
                foreach (PieceOrientation orientation in orientations)
                {
                    Assert.That(orientation.Tiles.Count, Is.EqualTo(5), $"{type}:{orientation.Index}");
                    Assert.That(orientation.Tiles.Distinct().Count(), Is.EqualTo(5), $"{type}:{orientation.Index}");
                }
            }

            Assert.That(catalog.GetOrientations(PieceType.X).Count, Is.EqualTo(1));
            Assert.That(catalog.GetOrientations(PieceType.I).Count, Is.EqualTo(2));
        }

        [Test]
        public void PlacementOutsideBoard_IsRejectedWithoutChangingState()
        {
            var state = new GameState();
            GameMove move = Place(PieceType.P, 180, false, 0, -5);

            bool applied = rules.TryApplyMove(state, move, out GameResult result);

            Assert.That(applied, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(MoveRejectionReason.OutsideBoard));
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.Zero);
            Assert.That(state.GetRemainingPieces(false, PieceType.P), Is.EqualTo(5));
        }

        [Test]
        public void PAtWrongStartingEdge_IsRejected()
        {
            var state = new GameState();

            bool applied = rules.TryApplyMove(
                state,
                Place(PieceType.P, 180, false, 26, 2),
                out GameResult result);

            Assert.That(applied, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(MoveRejectionReason.InvalidStartPosition));
        }

        [Test]
        public void ExistingOpeningFixture_AllMovesAreLegal()
        {
            var state = new GameState();
            var moves = new[]
            {
                Place(PieceType.P, 180, false, 26, 1),
                Place(PieceType.P, 0, false, 14, 28),
                Place(PieceType.W, 270, false, 27, 4),
                Place(PieceType.V, 0, false, 15, 25),
                Place(PieceType.V, 90, false, 30, 6),
                Place(PieceType.V, 180, false, 18, 23),
            };

            foreach (GameMove move in moves)
            {
                Assert.That(rules.TryApplyMove(state, move, out GameResult result), Is.True, result.RejectionReason.ToString());
            }

            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.Status, Is.EqualTo(GameStatus.InProgress));
            Assert.That(state.Player1Depth, Is.Zero);
            Assert.That(state.Player2Depth, Is.Zero);
            Assert.That(state.OccupiedCellCount, Is.EqualTo(30));
        }

        [Test]
        public void Overlap_IsRejectedWithoutChangingTurn()
        {
            var state = new GameState();
            Apply(state, Place(PieceType.P, 180, false, 26, 1));
            Apply(state, Place(PieceType.P, 0, false, 14, 28));

            bool applied = rules.TryApplyMove(
                state,
                Place(PieceType.P, 180, false, 26, 1),
                out GameResult result);

            Assert.That(applied, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(MoveRejectionReason.Overlap));
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.EqualTo(10));
        }

        [Test]
        public void PieceNotConnectedToOwnMagnet_IsRejected()
        {
            var state = new GameState();
            Apply(state, Place(PieceType.P, 180, false, 26, 1));
            Apply(state, Place(PieceType.P, 0, false, 14, 28));

            bool applied = rules.TryApplyMove(
                state,
                Place(PieceType.W, 270, false, 40, 10),
                out GameResult result);

            Assert.That(applied, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(MoveRejectionReason.NotConnectedToOwnDragon));
        }

        [Test]
        public void ContactWithOpponentPieces_IsAllowed()
        {
            var state = new GameState();
            var moves = new[]
            {
                Place(PieceType.P, 180, false, 26, 1),
                Place(PieceType.P, 0, false, 27, 28),
                Place(PieceType.I, 0, false, 26, 5),
                Place(PieceType.I, 0, false, 27, 24),
                Place(PieceType.I, 0, false, 26, 10),
                Place(PieceType.I, 0, false, 27, 19),
                Place(PieceType.I, 0, false, 26, 15),
                Place(PieceType.I, 0, false, 27, 14),
            };

            foreach (GameMove move in moves)
            {
                Apply(state, move);
            }

            Assert.That(state.TryGetCell(26, 15, out BoardCell player1Cell), Is.True);
            Assert.That(state.TryGetCell(27, 15, out BoardCell player2Cell), Is.True);
            Assert.That(player1Cell.Player, Is.False);
            Assert.That(player2Cell.Player, Is.True);
        }

        [Test]
        public void LegalMoveGenerator_ReturnsOnlyApplicableMovesAndAlwaysIncludesPass()
        {
            var state = new GameState();
            IReadOnlyList<GameMove> moves = rules.GetLegalMoves(state);

            Assert.That(moves.Last().IsPass, Is.True);
            Assert.That(moves.Any(move => !move.IsPass && move.PieceType == PieceType.P), Is.True);
            Assert.That(moves.Any(move => !move.IsPass && move.PieceType != PieceType.P), Is.False);

            foreach (GameMove move in moves)
            {
                GameState clone = rules.Clone(state);
                Assert.That(rules.TryApplyMove(clone, move, out GameResult result), Is.True, $"{move}: {result.RejectionReason}");
            }
        }

        [Test]
        public void LegalMoveAnalysis_ForOtherPlayerDoesNotChangeStateTurn()
        {
            var state = new GameState();

            IReadOnlyList<GameMove> player1Moves = rules.GetLegalMoves(state, false);
            IReadOnlyList<GameMove> player2Moves = rules.GetLegalMoves(state, true);

            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.Zero);
            Assert.That(player1Moves.Any(move => !move.IsPass && move.Y < GameState.BoardHeight / 2), Is.True);
            Assert.That(player2Moves.Any(move => !move.IsPass && move.Y >= GameState.BoardHeight / 2), Is.True);
            Assert.That(player1Moves.Count, Is.EqualTo(player2Moves.Count));
        }

        [Test]
        public void TouchdownMoveAnalysis_MatchesTouchdownsInAllLegalMoves()
        {
            var state = new GameState();
            Apply(state, Place(PieceType.P, 180, false, 26, 1));
            Apply(state, Place(PieceType.P, 0, false, 14, 28));

            GameMove[] expected = rules.GetLegalMoves(state)
                .Where(move => !move.IsPass && move.PieceType == PieceType.td)
                .ToArray();
            IReadOnlyList<GameMove> actual = rules.GetLegalTouchdownMoves(state);

            Assert.That(actual, Is.EqualTo(expected));
            Assert.That(state.CurrentPlayer, Is.False);
        }

        [Test]
        public void AnalysisMoveForOtherPlayer_DoesNotChangeOriginalState()
        {
            var state = new GameState();
            GameMove player2Start = rules.GetLegalMoves(state, true)
                .First(move => !move.IsPass);

            Assert.That(
                rules.TryApplyMoveForPlayer(
                    state,
                    true,
                    player2Start,
                    out GameState next,
                    out GameResult result),
                Is.True,
                result.RejectionReason.ToString());
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.Zero);
            Assert.That(next.CurrentPlayer, Is.False);
            Assert.That(next.OccupiedCellCount, Is.EqualTo(5));
        }

        [Test]
        public void NormalContinuationAnalysis_DoesNotChangeState()
        {
            var state = new GameState();
            Apply(state, Place(PieceType.P, 180, false, 26, 1));
            Apply(state, Place(PieceType.P, 0, false, 14, 28));
            BoardCell startingDragon = default;
            Assert.That(state.TryGetCell(26, 1, out startingDragon), Is.True);

            bool hasContinuation = rules.HasNormalContinuation(
                state,
                false,
                startingDragon.DragonId);

            Assert.That(hasContinuation, Is.True);
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.OccupiedCellCount, Is.EqualTo(10));
        }

        [Test]
        public void TouchdownFixture_RemovesStartingPiecesAndFourPassesAwardTieToPlayer2()
        {
            var state = new GameState();
            var actions = new[]
            {
                Place(PieceType.P, 180, false, 26, 1),
                Place(PieceType.P, 0, false, 14, 28),
                Place(PieceType.td, 0, false, 26, 4),
                Place(PieceType.td, 180, false, 14, 25),
                GameMove.Pass(),
                GameMove.Pass(),
                GameMove.Pass(),
                GameMove.Pass(),
            };

            foreach (GameMove action in actions)
            {
                Assert.That(rules.TryApplyMove(state, action, out GameResult result), Is.True, result.RejectionReason.ToString());
            }

            Assert.That(state.Status, Is.EqualTo(GameStatus.Player2Won));
            Assert.That(state.TerminationReason, Is.EqualTo(GameTerminationReason.FourConsecutivePasses));
            Assert.That(state.Player1Depth, Is.EqualTo(5));
            Assert.That(state.Player2Depth, Is.EqualTo(5));
            Assert.That(state.ConsecutivePasses, Is.EqualTo(4));
            Assert.That(state.OccupiedCellCount, Is.EqualTo(10));
            Assert.That(state.TryGetCell(26, 0, out _), Is.False);
            Assert.That(state.TryGetCell(14, 29, out _), Is.False);
        }

        [Test]
        public void SuccessfulPlacement_ResetsConsecutivePasses()
        {
            var state = new GameState();
            Apply(state, GameMove.Pass());
            Apply(state, GameMove.Pass());
            Apply(state, Place(PieceType.P, 180, false, 26, 1));

            Assert.That(state.ConsecutivePasses, Is.Zero);
        }

        [Test]
        public void Clone_CanAdvanceWithoutChangingOriginal()
        {
            var original = new GameState();
            GameState clone = rules.Clone(original);

            Apply(clone, Place(PieceType.P, 180, false, 26, 1));

            Assert.That(original.OccupiedCellCount, Is.Zero);
            Assert.That(original.CurrentPlayer, Is.False);
            Assert.That(original.GetRemainingPieces(false, PieceType.P), Is.EqualTo(5));
            Assert.That(clone.OccupiedCellCount, Is.EqualTo(5));
            Assert.That(clone.GetRemainingPieces(false, PieceType.P), Is.EqualTo(4));
        }

        [Test]
        public void FivePPlacements_ExhaustStockAndSixthPIsRejected()
        {
            var state = new GameState();
            int[] player1X = { 2, 12, 22, 32, 42 };
            int[] player2X = { 7, 17, 27, 37, 47 };

            for (int i = 0; i < 5; i++)
            {
                Apply(state, Place(PieceType.P, 180, false, player1X[i], 1));
                Apply(state, Place(PieceType.P, 0, false, player2X[i], 28));
            }

            bool applied = rules.TryApplyMove(
                state,
                Place(PieceType.P, 180, false, 55, 1),
                out GameResult result);

            Assert.That(applied, Is.False);
            Assert.That(result.RejectionReason, Is.EqualTo(MoveRejectionReason.NoStock));
            Assert.That(state.GetRemainingPieces(false, PieceType.P), Is.Zero);
        }

        private GameMove Place(PieceType pieceType, int rotation, bool flipped, int x, int y)
        {
            int orientation = catalog.GetOrientationIndex(pieceType, rotation, flipped);
            return GameMove.Place(pieceType, orientation, x, y);
        }

        private void Apply(GameState state, GameMove move)
        {
            Assert.That(rules.TryApplyMove(state, move, out GameResult result), Is.True, $"{move}: {result.RejectionReason}");
        }
    }
}
