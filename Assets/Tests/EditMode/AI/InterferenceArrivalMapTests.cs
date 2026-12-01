using System;
using System.Linq;
using System.Reflection;
using Goryujin.GameCore;
using NUnit.Framework;

namespace Goryujin.AI.Tests
{
    public sealed class InterferenceArrivalMapTests
    {
        [TestCase(false)]
        [TestCase(true)]
        public void RecalculationRespectsFixedOwnershipAndNeverShortensDistances(bool withDragons)
        {
            var rules = new GameRules();
            var state = new GameState();
            if (withDragons)
            {
                Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 2, 30, 1), out _), Is.True);
                Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 0, 29, 28), out _), Is.True);
            }
            var calculator = new ArrivalMapCalculator(rules);
            var beforeMoves = rules.GetLegalMoves(state).ToArray();
            ArrivalMap original = calculator.Calculate(state);
            InterferenceArrivalMap result = calculator.CalculateWithInterference(state, original);
            Assert.That(result.FirstArrival, Is.SameAs(original));
            Assert.That(result.WithInterference, Is.Not.SameAs(original));
            foreach (bool player in new[] { false, true })
            {
                PlayerArrivalMap before = player ? original.Player2 : original.Player1;
                PlayerArrivalMap after = player ? result.WithInterference.Player2 : result.WithInterference.Player1;
                ArrivalOwner enemy = player ? ArrivalOwner.Player1 : ArrivalOwner.Player2;
                for (int x = 0; x < GameState.BoardWidth; x++)
                    for (int y = 0; y < GameState.BoardHeight; y++)
                    {
                        Assert.That(after.GetDistance(x, y), Is.GreaterThanOrEqualTo(before.GetDistance(x, y)));
                        if (original.GetOwner(x, y) == enemy && before.GetDistance(x, y) != PlayerArrivalMap.Unreachable)
                            Assert.That(after.GetDistance(x, y), Is.GreaterThan(before.GetDistance(x, y)));
                        Assert.That(after.GetDistance(x, y) == PlayerArrivalMap.Unreachable,
                            Is.EqualTo(before.GetDistance(x, y) == PlayerArrivalMap.Unreachable));
                        if (before.GetDistance(x, y) != PlayerArrivalMap.Unreachable)
                            Assert.That(after.GetDistance(x, y), Is.LessThanOrEqualTo(before.GetDistance(x, y) * 2));
                        if (state.TryGetCell(x, y, out BoardCell cell) && cell.Player == player)
                            Assert.That(after.GetDistance(x, y), Is.Zero);
                        for (int d = 0; d < 4; d++)
                            Assert.That(after.GetConnectionDistance(x, y, (ConnectionDirection)d),
                                Is.GreaterThanOrEqualTo(before.GetConnectionDistance(x, y, (ConnectionDirection)d)));
                    }
            }
            // 元の①②の距離・盤面・持ち駒を再計算で書き換えない。
            ArrivalMap repeated = calculator.Calculate(state);
            AssertMapsEqual(original, repeated);
            CollectionAssert.AreEqual(beforeMoves, rules.GetLegalMoves(state));
            Assert.That(state.MoveCount, Is.EqualTo(withDragons ? 2 : 0));
            Assert.That(state.GetRemainingPieces(false, PieceType.P), Is.EqualTo(withDragons ? 4 : 5));
        }

        [Test]
        public void UnownedCellsStayTraversable()
        {
            var state = new GameState();
            var calculator = new ArrivalMapCalculator();
            // 所属なしの入力では、通常の距離計算と完全に一致する。
            ArrivalMap unowned = CreateOwnership(state, (x, y) => ArrivalOwner.Unreachable);
            ArrivalMap expected = calculator.Calculate(state);
            ArrivalMap actual = calculator.CalculateWithInterference(state, unowned).WithInterference;
            AssertMapsEqual(expected, actual);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void TiedWallPenalizesOnlyThePlayerWhoMovesSecond(bool secondTurn)
        {
            var state = new GameState();
            if (secondTurn) Assert.That(new GameRules().TryApplyMove(state, GameMove.Pass(), out _), Is.True);
            ArrivalMap tiedWall = CreateOwnership(state, (x, y) => ArrivalOwner.Unreachable, 10);
            var calculator = new ArrivalMapCalculator();
            InterferenceArrivalMap result = calculator.CalculateWithInterference(state, tiedWall);
            PlayerArrivalMap directMap = calculator.Calculate(state, !secondTurn);
            Assert.That(result.FirstArrival.GetOwner(30, 10), Is.EqualTo(secondTurn ? ArrivalOwner.Player2 : ArrivalOwner.Player1));
            for (int x = 0; x < GameState.BoardWidth; x++)
            {
                PlayerArrivalMap blocked = secondTurn ? result.WithInterference.Player1 : result.WithInterference.Player2;
                int targetY = secondTurn ? 20 : 5;
                int direct = directMap.GetDistance(x, targetY);
                Assert.That(blocked.GetDistance(x, targetY), Is.GreaterThan(direct));
                Assert.That(blocked.GetDistance(x, targetY), Is.LessThan(PlayerArrivalMap.Unreachable));
            }
            PlayerArrivalMap free = secondTurn ? result.WithInterference.Player2 : result.WithInterference.Player1;
            Assert.That(free.GetDistance(30, secondTurn ? 0 : 29), Is.LessThan(PlayerArrivalMap.Unreachable));
        }

        [Test]
        public void ContestedCellsRemainReachableWithExtraCost()
        {
            var state = new GameState();
            var calculator = new ArrivalMapCalculator();
            ArrivalMap wall = CreateOwnership(state, (x, y) => y == 10 && x < 55 ? ArrivalOwner.Player2 : ArrivalOwner.Unreachable);
            int direct = calculator.Calculate(state, false).GetDistance(0, 20);
            ArrivalMap detour = calculator.CalculateWithInterference(state, wall).WithInterference;
            Assert.That(detour.Player1.GetDistance(0, 20), Is.GreaterThan(direct));
            Assert.That(detour.Player1.GetDistance(0, 20), Is.LessThan(PlayerArrivalMap.Unreachable));
            PlayerArrivalMap original = calculator.Calculate(state, false);
            for (int x = 0; x < 55; x++)
            {
                Assert.That(detour.Player1.GetDistance(x, 10), Is.LessThan(PlayerArrivalMap.Unreachable));
                Assert.That(detour.Player1.GetDistance(x, 10), Is.GreaterThan(original.GetDistance(x, 10)));
            }
        }

        [Test]
        public void ContestedStartingPiecesRemainSourcesAndPayOncePerPlacement()
        {
            var state = new GameState();
            ArrivalMap wall = CreateOwnership(state, (x, y) => ArrivalOwner.Player2);
            var calculator = new ArrivalMapCalculator();
            Assert.That(calculator.Calculate(state, false).GetDistance(30, 5), Is.LessThan(PlayerArrivalMap.Unreachable));
            ArrivalMap blocked = calculator.CalculateWithInterference(state, wall).WithInterference;
            PlayerArrivalMap original = calculator.Calculate(state, false);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                    Assert.That(blocked.Player1.GetDistance(x, y), Is.EqualTo(original.GetDistance(x, y) * 2));
        }

        [Test]
        public void FirstMoveCostChecksEveryTileIncludingTd()
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 2, 30, 1), out _), Is.True);
            ArrivalMap ownership = CreateOwnership(state, (x, y) => (x == 30 && y == 5) || (x == 40 && y == 1)
                ? ArrivalOwner.Player2 : ArrivalOwner.Unreachable);
            ArrivalMap blocked = new ArrivalMapCalculator(rules).CalculateWithInterference(state, ownership).WithInterference;
            var expected = new System.Collections.Generic.HashSet<GridPoint>();
            bool blockedTd = false;
            foreach (GameMove move in rules.GetLegalMoves(state, false).Where(m => !m.IsPass))
            {
                rules.ShapeCatalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation shape);
                var tiles = shape.Tiles.Select(t => new GridPoint(t.X + move.X, t.Y + move.Y)).ToArray();
                if (tiles.Any(t => ownership.GetOwner(t.X, t.Y) == ArrivalOwner.Player2))
                {
                    blockedTd |= move.PieceType == PieceType.td;
                    continue;
                }
                foreach (GridPoint tile in tiles) expected.Add(tile);
            }
            Assert.That(blockedTd, Is.True, "Exercise a TD whose footprint crosses a forbidden cell.");
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                    Assert.That(blocked.Player1.GetDistance(x, y) == 1, Is.EqualTo(expected.Contains(new GridPoint(x, y))));
            Assert.That(blocked.Player1.GetDistance(30, 5), Is.EqualTo(2));
            Assert.That(blocked.Player1.GetDistance(40, 1), Is.EqualTo(2));
        }

        [Test]
        public void RouteCanAvoidRepeatedPenaltiesByGoingAroundContestedArea()
        {
            var state = new GameState();
            var calculator = new ArrivalMapCalculator();
            ArrivalMap ownership = CreateOwnership(state, (x, y) => x < 30 ? ArrivalOwner.Player2 : ArrivalOwner.Unreachable);
            ArrivalMap result = calculator.CalculateWithInterference(state, ownership).WithInterference;
            Assert.That(result.Player1.GetDistance(29, 20), Is.LessThan(result.Player1.GetDistance(0, 20)));
        }

        [Test]
        public void PenaltiesDoNotConsumePieceBudget()
        {
            var rules = new GameRules();
            var state = new GameState();
            var stock = (int[,])typeof(GameState).GetField("remainingPieces", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state);
            foreach (PieceType type in PieceShapeCatalog.NormalPieceTypes) stock[0, (int)type] = 0;
            stock[0, (int)PieceType.P] = 1;
            ArrivalMap ownership = CreateOwnership(state, (x, y) => ArrivalOwner.Player2);
            var calculator = new ArrivalMapCalculator(rules);
            PlayerArrivalMap original = calculator.Calculate(state, false);
            PlayerArrivalMap weighted = calculator.CalculateWithInterference(state, ownership).WithInterference.Player1;
            bool sawTd = false;
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    int distance = original.GetDistance(x, y);
                    Assert.That(weighted.GetDistance(x, y), Is.EqualTo(distance == PlayerArrivalMap.Unreachable ? distance : distance * 2));
                    sawTd |= distance == 2;
                }
            Assert.That(sawTd, Is.True);
        }

        [Test]
        public void AutomaticCalculationMatchesExplicitFirstArrival()
        {
            var state = new GameState();
            var calculator = new ArrivalMapCalculator();
            var automatic = calculator.CalculateWithInterference(state);
            var explicitResult = calculator.CalculateWithInterference(state, calculator.Calculate(state));
            AssertMapsEqual(automatic.FirstArrival, explicitResult.FirstArrival);
            AssertMapsEqual(automatic.WithInterference, explicitResult.WithInterference);
            Assert.Throws<ArgumentNullException>(() => calculator.CalculateWithInterference(null));
            Assert.Throws<ArgumentNullException>(() => calculator.CalculateWithInterference(state, null));
            Assert.That(new GameRules().TryApplyMove(state, GameMove.Pass(), out _), Is.True);
            Assert.Throws<ArgumentException>(() => calculator.CalculateWithInterference(state, automatic.FirstArrival));
        }

        [TestCase(0)]
        [TestCase(1)]
        [TestCase(2)]
        public void SmallPieceBudgetKeepsReachabilityWithMixedRouteCosts(int pattern)
        {
            var state = new GameState();
            var rules = new GameRules();
            Assert.That(rules.TryApplyMove(state, GameMove.Place(PieceType.P, 2, 30, 1), out _), Is.True);
            var stock = (int[,])typeof(GameState).GetField("remainingPieces", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(state);
            foreach (PieceType type in PieceShapeCatalog.NormalPieceTypes) stock[0, (int)type] = 0;
            stock[0, (int)PieceType.I] = 1;
            stock[0, (int)PieceType.L] = 1;
            ArrivalMap ownership = CreateOwnership(state, (x, y) =>
                (pattern == 0 ? x % 3 == 0 : pattern == 1 ? y % 3 == 0 : (x + y) % 4 == 0)
                ? ArrivalOwner.Player2 : ArrivalOwner.Unreachable);
            var calculator = new ArrivalMapCalculator(rules);
            PlayerArrivalMap direct = calculator.Calculate(state, false);
            PlayerArrivalMap weighted = calculator.CalculateWithInterference(state, ownership).WithInterference.Player1;
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    int distance = direct.GetDistance(x, y), cost = weighted.GetDistance(x, y);
                    Assert.That(cost == PlayerArrivalMap.Unreachable, Is.EqualTo(distance == PlayerArrivalMap.Unreachable));
                    if (distance != PlayerArrivalMap.Unreachable) Assert.That(cost, Is.InRange(distance, distance * 2));
                }
        }

        // 固定の先着範囲を作り、盤面の障害物とは別に禁止マスの効果を検証する。
        private static ArrivalMap CreateOwnership(GameState state, Func<int, int, ArrivalOwner> owner, int tieRow = -1)
        {
            var first = (PlayerArrivalMap)Activator.CreateInstance(typeof(PlayerArrivalMap), true);
            var second = (PlayerArrivalMap)Activator.CreateInstance(typeof(PlayerArrivalMap), true);
            MethodInfo reach = typeof(PlayerArrivalMap).GetMethod("ReachCell", BindingFlags.Instance | BindingFlags.NonPublic);
            for (int x = 0; x < GameState.BoardWidth; x++)
                for (int y = 0; y < GameState.BoardHeight; y++)
                {
                    ArrivalOwner cellOwner = owner(x, y);
                    if (cellOwner == ArrivalOwner.Player1 || y == tieRow) reach.Invoke(first, new object[] { x, y, 1 });
                    if (cellOwner == ArrivalOwner.Player2 || y == tieRow) reach.Invoke(second, new object[] { x, y, 1 });
                }
            return (ArrivalMap)Activator.CreateInstance(typeof(ArrivalMap), BindingFlags.Instance | BindingFlags.NonPublic,
                null, new object[] { first, second, state.CurrentPlayer }, null);
        }

        private static void AssertMapsEqual(ArrivalMap expected, ArrivalMap actual)
        {
            foreach (bool player in new[] { false, true })
            {
                PlayerArrivalMap first = player ? expected.Player2 : expected.Player1;
                PlayerArrivalMap second = player ? actual.Player2 : actual.Player1;
                for (int x = 0; x < GameState.BoardWidth; x++)
                    for (int y = 0; y < GameState.BoardHeight; y++)
                    {
                        Assert.That(second.GetDistance(x, y), Is.EqualTo(first.GetDistance(x, y)));
                        for (int d = 0; d < 4; d++)
                            Assert.That(second.GetConnectionDistance(x, y, (ConnectionDirection)d), Is.EqualTo(first.GetConnectionDistance(x, y, (ConnectionDirection)d)));
                    }
            }
        }
    }
}

