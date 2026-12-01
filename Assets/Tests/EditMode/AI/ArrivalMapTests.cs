using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.Tests
{
    public sealed class ArrivalMapTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void OneMoveCellsMatchLegalMoves(bool withDragon)
        {
            var rules = new GameRules();
            var state = new GameState();
            if (withDragon)
                Assert.That(rules.TryApplyMove(state, rules.GetLegalMoves(state).First(m => !m.IsPass), out _), Is.True);
            ArrivalMap maps = new ArrivalMapCalculator(rules).Calculate(state);
            foreach (bool player in new[] { false, true })
            {
                var expected = new HashSet<GridPoint>();
                foreach (GameMove move in rules.GetLegalMoves(state, player).Where(m => !m.IsPass))
                {
                    rules.ShapeCatalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation shape);
                    foreach (GridPoint tile in shape.Tiles) expected.Add(new GridPoint(tile.X + move.X, tile.Y + move.Y));
                }
                PlayerArrivalMap map = player ? maps.Player2 : maps.Player1;
                for (int x = 0; x < GameState.BoardWidth; x++)
                    for (int y = 0; y < GameState.BoardHeight; y++)
                    {
                        bool own = state.TryGetCell(x, y, out BoardCell cell) && cell.Player == player;
                        Assert.That(map.GetDistance(x, y) == 1, Is.EqualTo(expected.Contains(new GridPoint(x, y)) && !own), $"{player}: {x},{y}");
                        if (own) Assert.That(map.GetDistance(x, y), Is.Zero);
                        if (state.TryGetCell(x, y, out cell) && cell.Player != player)
                            Assert.That(map.GetDistance(x, y), Is.EqualTo(PlayerArrivalMap.Unreachable));
                    }
            }
        }

        [Test]
        public void NoPAndNoDragonCannotReachAnyCell()
        {
            var state = new GameState();
            SetStock(state, false, PieceType.P, 0);
            ArrivalMap map = new ArrivalMapCalculator().Calculate(state);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    Assert.That(map.Player1.GetDistance(x, y), Is.EqualTo(PlayerArrivalMap.Unreachable));
                    Assert.That(map.GetOwner(x, y), Is.EqualTo(ArrivalOwner.Player2));
                }
        }

        [Test]
        public void ExistingDragonStillExtendsWithoutP()
        {
            var rules = new GameRules();
            var state = new GameState();
            GameMove start = rules.GetLegalMoves(state).First(m => !m.IsPass);
            Assert.That(rules.TryApplyMove(state, start, out _), Is.True);
            SetStock(state, false, PieceType.P, 0);
            PlayerArrivalMap map = new ArrivalMapCalculator(rules).Calculate(state, false);
            GameMove continuation = rules.GetLegalMoves(state, false).First(m => !m.IsPass && m.PieceType != PieceType.td);
            rules.ShapeCatalog.TryGetOrientation(continuation.PieceType, continuation.Orientation, out PieceOrientation shape);
            foreach (GridPoint tile in shape.Tiles)
                Assert.That(map.GetDistance(tile.X + continuation.X, tile.Y + continuation.Y), Is.EqualTo(1));
            Assert.That(map.GetDistance(50, 15), Is.LessThan(PlayerArrivalMap.Unreachable));
        }

        [Test]
        public void TiesFollowTurnAndBothUnreachableStayUnowned()
        {
            var first = (PlayerArrivalMap)Activator.CreateInstance(typeof(PlayerArrivalMap), true);
            var second = (PlayerArrivalMap)Activator.CreateInstance(typeof(PlayerArrivalMap), true);
            MethodInfo reach = typeof(PlayerArrivalMap).GetMethod("ReachCell", BindingFlags.Instance | BindingFlags.NonPublic);
            reach.Invoke(first, new object[] { 2, 3, 4 });
            reach.Invoke(second, new object[] { 2, 3, 4 });
            reach.Invoke(first, new object[] { 4, 5, 2 });
            reach.Invoke(second, new object[] { 4, 5, 3 });
            ArrivalMap firstTurn = CreateMap(first, second, false);
            ArrivalMap secondTurn = CreateMap(first, second, true);
            Assert.That(firstTurn.GetOwner(2, 3), Is.EqualTo(ArrivalOwner.Player1));
            Assert.That(secondTurn.GetOwner(2, 3), Is.EqualTo(ArrivalOwner.Player2));
            Assert.That(secondTurn.GetOwner(4, 5), Is.EqualTo(ArrivalOwner.Player1));
            Assert.That(firstTurn.GetOwner(0, 0), Is.EqualTo(ArrivalOwner.Unreachable));
        }

        [Test]
        public void StartingEndpointHasDirectionAndExtendsBeyondFirstMove()
        {
            var state = new GameState();
            var rules = new GameRules();
            PlayerArrivalMap map = new ArrivalMapCalculator(rules).Calculate(state, false);
            GameMove start = rules.GetLegalMoves(state).First(m => !m.IsPass);
            rules.ShapeCatalog.TryGetOrientation(start.PieceType, start.Orientation, out PieceOrientation shape);
            MagnetPoint magnet = shape.Magnets[0];
            int mx2 = magnet.X2 + start.X * 2, my2 = magnet.Y2 + start.Y * 2;
            int[] dx = { -1, 1, 0, 0 }, dy = { 0, 0, -1, 1 };
            foreach (GridPoint tile in shape.Tiles)
                for (int d = 0; d < 4; d++)
                    if ((tile.X + start.X) * 2 + dx[d] == mx2 && (tile.Y + start.Y) * 2 + dy[d] == my2)
                        Assert.That(map.GetConnectionDistance(tile.X + start.X, tile.Y + start.Y, (ConnectionDirection)d), Is.EqualTo(1));
            Assert.That(map.GetDistance(30, 15), Is.InRange(2, 61));
        }

        [Test]
        public void TdDoesNotCreateNewEndpointsAndNoNormalStockStopsExpansion()
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, rules.GetLegalMoves(state).First(m => !m.IsPass), out _), Is.True);
            foreach (PieceType type in PieceShapeCatalog.NormalPieceTypes) SetStock(state, false, type, 0);
            var expected = new HashSet<GridPoint>();
            foreach (GameMove move in rules.GetLegalTouchdownMoves(state, false))
            {
                rules.ShapeCatalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation shape);
                foreach (GridPoint tile in shape.Tiles) expected.Add(new GridPoint(tile.X + move.X, tile.Y + move.Y));
            }
            Assert.That(expected.Count, Is.GreaterThan(0));
            PlayerArrivalMap map = new ArrivalMapCalculator(rules).Calculate(state, false);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    if (state.TryGetCell(x, y, out _)) continue;
                    Assert.That(map.GetDistance(x, y), Is.EqualTo(expected.Contains(new GridPoint(x, y)) ? 1 : PlayerArrivalMap.Unreachable));
                    for (int d = 0; d < 4; d++)
                        Assert.That(map.GetConnectionDistance(x, y, (ConnectionDirection)d), Is.EqualTo(PlayerArrivalMap.Unreachable));
                }
        }

        [Test]
        public void SolidOpponentWallBlocksRoutesAndEmptyBoardIsSymmetric()
        {
            var state = new GameState();
            var calculator = new ArrivalMapCalculator();
            ArrivalMap empty = calculator.Calculate(state);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                    Assert.That(empty.Player1.GetDistance(x, y), Is.EqualTo(empty.Player2.GetDistance(x, GameState.BoardHeight - 1 - y)));

            MethodInfo setCell = typeof(GameState).GetMethod("SetCell", BindingFlags.Instance | BindingFlags.NonPublic);
            for (int x = 0; x < GameState.BoardWidth; x++)
                setCell.Invoke(state, new object[] { new GridPoint(x, 10), true, 0 });
            PlayerArrivalMap blocked = calculator.Calculate(state, false);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 10; y < GameState.BoardHeight; y++)
                    Assert.That(blocked.GetDistance(x, y), Is.EqualTo(PlayerArrivalMap.Unreachable));
            Assert.That(blocked.GetDistance(30, 5), Is.LessThan(PlayerArrivalMap.Unreachable));
        }

        [Test]
        public void CalculationDoesNotModifyStateAndRejectsInvalidCoordinates()
        {
            var state = new GameState();
            var rules = new GameRules();
            var before = rules.GetLegalMoves(state).ToArray();
            ArrivalMap map = new ArrivalMapCalculator(rules).Calculate(state);
            Assert.That(state.OccupiedCellCount, Is.Zero);
            Assert.That(state.MoveCount, Is.Zero);
            Assert.That(state.CurrentPlayer, Is.False);
            Assert.That(state.GetRemainingPieces(false, PieceType.P), Is.EqualTo(5));
            CollectionAssert.AreEqual(before, rules.GetLegalMoves(state));
            Assert.Throws<ArgumentOutOfRangeException>(() => map.GetOwner(-1, 0));
            Assert.Throws<ArgumentOutOfRangeException>(() => map.Player1.GetConnectionDistance(0, 0, (ConnectionDirection)4));
        }

        private static void SetStock(GameState state, bool player, PieceType type, int count)
        {
            var stock = (int[,])typeof(GameState).GetField("remainingPieces", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state);
            stock[player ? 1 : 0, (int)type] = count;
        }

        private static ArrivalMap CreateMap(PlayerArrivalMap first, PlayerArrivalMap second, bool turn)
        {
            return (ArrivalMap)Activator.CreateInstance(typeof(ArrivalMap), BindingFlags.Instance | BindingFlags.NonPublic,
                null, new object[] { first, second, turn }, null);
        }
    }
}
