using System.Collections.Generic;
using System.Linq;

namespace Goryujin.GameCore
{
    /// <summary>
    /// 開始辺と使用可能なマグネットから候補を逆算し、合法手だけを列挙します。
    /// </summary>
    public sealed class LegalMoveGenerator
    {
        private readonly PieceShapeCatalog catalog;

        public LegalMoveGenerator(PieceShapeCatalog catalog)
        {
            this.catalog = catalog;
        }

        public IReadOnlyList<GameMove> Generate(GameState state)
        {
            if (state.IsFinished)
            {
                return new List<GameMove>();
            }

            var moves = new HashSet<GameMove>();
            bool player = state.CurrentPlayer;

            foreach (PieceType pieceType in PieceShapeCatalog.NormalPieceTypes)
            {
                if (state.GetRemainingPieces(player, pieceType) <= 0)
                {
                    continue;
                }

                foreach (PieceOrientation orientation in catalog.GetOrientations(pieceType))
                {
                    if (pieceType == PieceType.P)
                    {
                        AddStartingMoves(state, orientation, moves);
                    }
                    else
                    {
                        AddConnectedMoves(state, pieceType, orientation, moves);
                    }
                }
            }

            foreach (PieceOrientation orientation in catalog.GetOrientations(PieceType.td))
            {
                AddConnectedMoves(state, PieceType.td, orientation, moves);
            }

            var result = moves
                .OrderBy(move => (int)move.PieceType)
                .ThenBy(move => move.Orientation)
                .ThenBy(move => move.Y)
                .ThenBy(move => move.X)
                .ToList();
            result.Add(GameMove.Pass());
            return result;
        }

        /// <summary>
        /// TD駒の合法手だけを列挙します。戦術探索で全種類の駒を調べ直さずに済ませるために使用します。
        /// </summary>
        public IReadOnlyList<GameMove> GenerateTouchdowns(GameState state)
        {
            if (state.IsFinished)
            {
                return new List<GameMove>();
            }

            var moves = new HashSet<GameMove>();
            foreach (PieceOrientation orientation in catalog.GetOrientations(PieceType.td))
            {
                AddConnectedMoves(state, PieceType.td, orientation, moves);
            }

            return moves
                .OrderBy(move => move.Orientation)
                .ThenBy(move => move.Y)
                .ThenBy(move => move.X)
                .ToList();
        }

        /// <summary>
        /// 指定した竜の先端から、TDと新しいPを除く通常駒を1枚以上つなげられるか調べます。
        /// </summary>
        public bool HasNormalContinuation(GameState state, int dragonId)
        {
            if (state.IsFinished)
            {
                return false;
            }

            bool player = state.CurrentPlayer;
            foreach (PieceType pieceType in PieceShapeCatalog.NormalPieceTypes)
            {
                if (pieceType == PieceType.P || state.GetRemainingPieces(player, pieceType) <= 0)
                {
                    continue;
                }

                foreach (PieceOrientation orientation in catalog.GetOrientations(pieceType))
                {
                    foreach (KeyValuePair<MagnetPoint, DragonConnection> target in state.EnumerateMagnets())
                    {
                        if (target.Value.Player != player || target.Value.DragonId != dragonId)
                        {
                            continue;
                        }

                        foreach (MagnetPoint localMagnet in orientation.MagnetArray)
                        {
                            int originX2 = target.Key.X2 - localMagnet.X2;
                            int originY2 = target.Key.Y2 - localMagnet.Y2;
                            if ((originX2 & 1) != 0 || (originY2 & 1) != 0)
                            {
                                continue;
                            }

                            var move = GameMove.Place(
                                pieceType,
                                orientation.Index,
                                originX2 / 2,
                                originY2 / 2);
                            if (GameRules.TryValidatePlacement(state, move, orientation, out _))
                            {
                                return true;
                            }
                        }
                    }
                }
            }

            return false;
        }

        private static void AddStartingMoves(
            GameState state,
            PieceOrientation orientation,
            ISet<GameMove> moves)
        {
            int targetPointerY2 = state.CurrentPlayer ? (GameState.BoardHeight * 2) - 3 : 1;
            int originY2 = targetPointerY2 - orientation.Pointer.Y2;
            if ((originY2 & 1) != 0)
            {
                return;
            }

            int y = originY2 / 2;
            int minX = orientation.TileArray.Min(point => point.X);
            int maxX = orientation.TileArray.Max(point => point.X);
            for (int x = -minX; x < GameState.BoardWidth - maxX; x++)
            {
                var move = GameMove.Place(PieceType.P, orientation.Index, x, y);
                if (GameRules.TryValidatePlacement(state, move, orientation, out _))
                {
                    moves.Add(move);
                }
            }
        }

        private static void AddConnectedMoves(
            GameState state,
            PieceType pieceType,
            PieceOrientation orientation,
            ISet<GameMove> moves)
        {
            foreach (KeyValuePair<MagnetPoint, DragonConnection> target in state.EnumerateMagnets())
            {
                if (target.Value.Player != state.CurrentPlayer)
                {
                    continue;
                }

                foreach (MagnetPoint localMagnet in orientation.MagnetArray)
                {
                    int originX2 = target.Key.X2 - localMagnet.X2;
                    int originY2 = target.Key.Y2 - localMagnet.Y2;
                    if ((originX2 & 1) != 0 || (originY2 & 1) != 0)
                    {
                        continue;
                    }

                    var move = GameMove.Place(pieceType, orientation.Index, originX2 / 2, originY2 / 2);
                    if (!moves.Contains(move)
                        && GameRules.TryValidatePlacement(state, move, orientation, out _))
                    {
                        moves.Add(move);
                    }
                }
            }
        }
    }
}
