using System;
using System.Collections.Generic;

namespace Goryujin.GameCore
{
    /// <summary>
    /// 五竜陣の正式ルールv1を、画面なしで進行させる入口です。
    /// </summary>
    public sealed class GameRules
    {
        private static readonly GridPoint[] NeighborDirections =
        {
            new GridPoint(-1, 0),
            new GridPoint(1, 0),
            new GridPoint(0, -1),
            new GridPoint(0, 1),
        };

        private readonly PieceShapeCatalog catalog;
        private readonly LegalMoveGenerator legalMoveGenerator;

        public PieceShapeCatalog ShapeCatalog => catalog;

        public GameRules()
            : this(new PieceShapeCatalog())
        {
        }

        public GameRules(PieceShapeCatalog catalog)
        {
            this.catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
            legalMoveGenerator = new LegalMoveGenerator(catalog);
        }

        public IReadOnlyList<GameMove> GetLegalMoves(GameState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return legalMoveGenerator.Generate(state);
        }

        /// <summary>
        /// 局面を変更せず、指定したプレイヤーが次に指すと仮定した合法手を返します。
        /// 相手の即時勝利を調べる戦術探索などで使用します。
        /// </summary>
        public IReadOnlyList<GameMove> GetLegalMoves(GameState state, bool player)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            GameState analysisState = state.Clone();
            analysisState.CurrentPlayer = player;
            return legalMoveGenerator.Generate(analysisState);
        }

        public IReadOnlyList<GameMove> GetLegalTouchdownMoves(GameState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return legalMoveGenerator.GenerateTouchdowns(state);
        }

        /// <summary>
        /// 局面を変更せず、指定したプレイヤーのTD合法手だけを返します。
        /// </summary>
        public IReadOnlyList<GameMove> GetLegalTouchdownMoves(GameState state, bool player)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            GameState analysisState = state.Clone();
            analysisState.CurrentPlayer = player;
            return legalMoveGenerator.GenerateTouchdowns(analysisState);
        }

        /// <summary>
        /// 元の局面を変更せず、指定したプレイヤーの手として1手進めた解析用局面を作ります。
        /// </summary>
        public bool TryApplyMoveForPlayer(
            GameState state,
            bool player,
            GameMove move,
            out GameState next,
            out GameResult result)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            next = state.Clone();
            next.CurrentPlayer = player;
            return TryApplyMove(next, move, out result);
        }

        /// <summary>
        /// 局面を変更せず、指定した竜へ次の通常駒を接続できるか調べます。
        /// </summary>
        public bool HasNormalContinuation(GameState state, bool player, int dragonId)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            GameState analysisState = state.Clone();
            analysisState.CurrentPlayer = player;
            return legalMoveGenerator.HasNormalContinuation(analysisState, dragonId);
        }

        public GameState Clone(GameState state)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            return state.Clone();
        }

        public bool TryApplyMove(GameState state, GameMove move, out GameResult result)
        {
            if (state == null)
            {
                throw new ArgumentNullException(nameof(state));
            }

            if (move == null)
            {
                throw new ArgumentNullException(nameof(move));
            }

            if (state.IsFinished)
            {
                result = Rejected(state, MoveRejectionReason.GameAlreadyFinished);
                return false;
            }

            if (move.IsPass)
            {
                ApplyPass(state);
                result = Applied(state);
                return true;
            }

            if (!Enum.IsDefined(typeof(PieceType), move.PieceType))
            {
                result = Rejected(state, MoveRejectionReason.InvalidPiece);
                return false;
            }

            if (!catalog.TryGetOrientation(move.PieceType, move.Orientation, out PieceOrientation orientation))
            {
                result = Rejected(state, MoveRejectionReason.InvalidOrientation);
                return false;
            }

            if (!TryValidatePlacement(state, move, orientation, out ValidatedPlacement placement))
            {
                result = Rejected(state, placement.RejectionReason);
                return false;
            }

            ApplyPlacement(state, move, orientation, placement);
            result = Applied(state);
            return true;
        }

        internal static bool TryValidatePlacement(
            GameState state,
            GameMove move,
            PieceOrientation orientation,
            out ValidatedPlacement placement)
        {
            bool player = state.CurrentPlayer;
            bool isStartingPiece = move.PieceType == PieceType.P;
            bool isTouchdown = move.PieceType == PieceType.td;

            if (!isTouchdown && state.GetRemainingPieces(player, move.PieceType) <= 0)
            {
                placement = ValidatedPlacement.Rejected(MoveRejectionReason.NoStock);
                return false;
            }

            var cells = new GridPoint[orientation.TileArray.Length];
            for (int i = 0; i < orientation.TileArray.Length; i++)
            {
                GridPoint local = orientation.TileArray[i];
                var world = new GridPoint(local.X + move.X, local.Y + move.Y);
                if (!GameState.IsInsideBoard(world.X, world.Y))
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.OutsideBoard);
                    return false;
                }

                if (state.IsOccupied(world.X, world.Y))
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.Overlap);
                    return false;
                }

                cells[i] = world;
            }

            int ownContactCount = CountOwnContacts(state, cells, player);
            int dragonId = -1;

            if (isStartingPiece)
            {
                int pointerY2 = orientation.Pointer.Y2 + (move.Y * 2);
                int requiredY2 = player ? (GameState.BoardHeight * 2) - 3 : 1;
                if (pointerY2 != requiredY2)
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.InvalidStartPosition);
                    return false;
                }

                if (ownContactCount != 0)
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.InvalidOwnContactCount);
                    return false;
                }
            }
            else
            {
                if (!TryFindConnectedDragon(state, move, orientation, player, out dragonId))
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.NotConnectedToOwnDragon);
                    return false;
                }

                if (ownContactCount != 1)
                {
                    placement = ValidatedPlacement.Rejected(MoveRejectionReason.InvalidOwnContactCount);
                    return false;
                }
            }

            placement = ValidatedPlacement.Valid(cells, dragonId);
            return true;
        }

        private static int CountOwnContacts(GameState state, IReadOnlyList<GridPoint> cells, bool player)
        {
            int count = 0;
            foreach (GridPoint cell in cells)
            {
                foreach (GridPoint direction in NeighborDirections)
                {
                    int x = cell.X + direction.X;
                    int y = cell.Y + direction.Y;
                    if (GameState.IsInsideBoard(x, y) && state.IsOccupiedBy(x, y, player))
                    {
                        count++;
                    }
                }
            }

            return count;
        }

        private static bool TryFindConnectedDragon(
            GameState state,
            GameMove move,
            PieceOrientation orientation,
            bool player,
            out int dragonId)
        {
            foreach (MagnetPoint local in orientation.MagnetArray)
            {
                var world = new MagnetPoint(local.X2 + (move.X * 2), local.Y2 + (move.Y * 2));
                if (state.TryGetMagnet(world, out DragonConnection connection)
                    && connection.Player == player)
                {
                    dragonId = connection.DragonId;
                    return true;
                }
            }

            dragonId = -1;
            return false;
        }

        private static void ApplyPlacement(
            GameState state,
            GameMove move,
            PieceOrientation orientation,
            ValidatedPlacement placement)
        {
            bool player = state.CurrentPlayer;
            bool isTouchdown = move.PieceType == PieceType.td;
            int dragonId = move.PieceType == PieceType.P
                ? state.CreateDragon(player, placement.Cells)
                : placement.DragonId;

            foreach (GridPoint cell in placement.Cells)
            {
                state.SetCell(cell, player, dragonId);
            }

            if (!isTouchdown)
            {
                var magnets = new MagnetPoint[orientation.MagnetArray.Length];
                for (int i = 0; i < orientation.MagnetArray.Length; i++)
                {
                    MagnetPoint local = orientation.MagnetArray[i];
                    magnets[i] = new MagnetPoint(local.X2 + (move.X * 2), local.Y2 + (move.Y * 2));
                }

                state.ReplaceDragonMagnets(player, dragonId, magnets);
                state.DecrementStock(player, move.PieceType);
            }
            else
            {
                state.ReplaceDragonMagnets(player, dragonId, Array.Empty<MagnetPoint>());
                state.RemoveStartingPiece(player, dragonId);
                UpdateTouchdownResult(state, player, placement.Cells);
            }

            state.ConsecutivePasses = 0;
            state.MoveCount++;
            state.CurrentPlayer = !state.CurrentPlayer;
        }

        private static void UpdateTouchdownResult(GameState state, bool player, IReadOnlyList<GridPoint> cells)
        {
            if (player)
            {
                int minY = GameState.BoardHeight - 1;
                foreach (GridPoint cell in cells)
                {
                    minY = Math.Min(minY, cell.Y);
                }

                state.Player2ReachY = Math.Min(state.Player2ReachY, minY);
                if (minY == 0)
                {
                    state.Status = GameStatus.Player2Won;
                    state.TerminationReason = GameTerminationReason.Touchdown;
                }
            }
            else
            {
                int maxY = 0;
                foreach (GridPoint cell in cells)
                {
                    maxY = Math.Max(maxY, cell.Y);
                }

                state.Player1ReachY = Math.Max(state.Player1ReachY, maxY);
                if (maxY == GameState.BoardHeight - 1)
                {
                    state.Status = GameStatus.Player1Won;
                    state.TerminationReason = GameTerminationReason.Touchdown;
                }
            }
        }

        private static void ApplyPass(GameState state)
        {
            state.ConsecutivePasses++;
            state.MoveCount++;
            state.CurrentPlayer = !state.CurrentPlayer;

            if (state.ConsecutivePasses < 4)
            {
                return;
            }

            state.Status = state.Player1Depth > state.Player2Depth
                ? GameStatus.Player1Won
                : GameStatus.Player2Won;
            state.TerminationReason = GameTerminationReason.FourConsecutivePasses;
        }

        private static GameResult Applied(GameState state)
        {
            return new GameResult(true, state.Status, state.TerminationReason, MoveRejectionReason.None);
        }

        private static GameResult Rejected(GameState state, MoveRejectionReason reason)
        {
            return new GameResult(false, state.Status, state.TerminationReason, reason);
        }

        internal sealed class ValidatedPlacement
        {
            public GridPoint[] Cells { get; }
            public int DragonId { get; }
            public MoveRejectionReason RejectionReason { get; }

            private ValidatedPlacement(GridPoint[] cells, int dragonId, MoveRejectionReason rejectionReason)
            {
                Cells = cells;
                DragonId = dragonId;
                RejectionReason = rejectionReason;
            }

            public static ValidatedPlacement Valid(GridPoint[] cells, int dragonId)
            {
                return new ValidatedPlacement(cells, dragonId, MoveRejectionReason.None);
            }

            public static ValidatedPlacement Rejected(MoveRejectionReason reason)
            {
                return new ValidatedPlacement(Array.Empty<GridPoint>(), -1, reason);
            }
        }
    }
}
